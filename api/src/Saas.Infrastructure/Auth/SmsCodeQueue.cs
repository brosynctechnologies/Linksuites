using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Saas.Application.Auth;

namespace Saas.Infrastructure.Auth;

/// <summary>
/// "SMS me the code" requests, handled off the request path: the endpoint only adds the request here and answers 204 at once, so its
/// response takes the same time whether or not the account exists, has a confirmed phone or is over its limits. One reader looks each
/// request up and texts the code (<see cref="AuthService.SendOtpBySmsAsync"/>). Bounded: when full, new requests are dropped (the
/// emailed code still works). A request lost to a restart is only a code not sent.
/// </summary>
public sealed class SmsCodeQueue : BackgroundService
{
    public const int Capacity = 1000;

    private readonly IServiceScopeFactory scopes;
    private readonly ILogger<SmsCodeQueue> logger;
    private readonly Channel<OtpRequest> queue;
    private long added;
    private long handled;

    public SmsCodeQueue(IServiceScopeFactory scopes, ILogger<SmsCodeQueue> logger)
    {
        this.scopes = scopes;
        this.logger = logger;
        queue = Channel.CreateBounded<OtpRequest>(new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true },
            _ => Interlocked.Increment(ref handled)); // a dropped request counts as handled
    }

    /// <summary>Every request added so far has been handled or dropped (for tests).</summary>
    public bool Idle => Interlocked.Read(ref handled) == Interlocked.Read(ref added);

    /// <summary>Adds the request; never waits and never says whether it was kept.</summary>
    public void Enqueue(OtpRequest request)
    {
        Interlocked.Increment(ref added);
        queue.Writer.TryWrite(request);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var request in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<AuthService>().SendOtpBySmsAsync(request, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "SMS sign-in code: the request failed");
            }
            finally
            {
                Interlocked.Increment(ref handled);
            }
        }
    }
}

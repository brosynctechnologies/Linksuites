using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Saas.Application.Auth;

namespace Saas.Infrastructure.Auth;

/// <summary>
/// Security pass: "email me a code" and "I forgot my password", handled off the request path as <see cref="SmsCodeQueue"/> handles "SMS me
/// the code". The endpoint only adds the request here and answers 204 at once, so its response takes the same time whether or not the
/// address has an account (looking the account up, counting recent codes and writing the email would otherwise show it). One reader does
/// the work (<see cref="AuthService.RequestOtpAsync"/>, <see cref="PasswordService.ForgotAsync"/>). Bounded: when full, new requests are
/// dropped (the person asks again). A request lost to a restart is only an email not sent.
/// </summary>
public sealed class AccountEmailQueue : BackgroundService
{
    public const int Capacity = 1000;

    private abstract record Request;
    private sealed record Code(OtpRequest Otp) : Request;
    private sealed record Reset(ForgotPasswordRequest Forgot) : Request;

    private readonly IServiceScopeFactory scopes;
    private readonly ILogger<AccountEmailQueue> logger;
    private readonly Channel<Request> queue;
    private long added;
    private long handled;

    public AccountEmailQueue(IServiceScopeFactory scopes, ILogger<AccountEmailQueue> logger)
    {
        this.scopes = scopes;
        this.logger = logger;
        queue = Channel.CreateBounded<Request>(new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true },
            _ => Interlocked.Increment(ref handled)); // a dropped request counts as handled
    }

    /// <summary>Every request added so far has been handled or dropped (for tests).</summary>
    public bool Idle => Interlocked.Read(ref handled) == Interlocked.Read(ref added);

    /// <summary>Adds a code sign-in request; never waits and never says whether it was kept.</summary>
    public void EnqueueCode(OtpRequest request) => Add(new Code(request));

    /// <summary>Adds a forgotten-password request; never waits and never says whether it was kept.</summary>
    public void EnqueueReset(ForgotPasswordRequest request) => Add(new Reset(request));

    private void Add(Request request)
    {
        Interlocked.Increment(ref added);
        queue.Writer.TryWrite(request); // when full, the drop callback counts it as handled
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var request in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                var services = scope.ServiceProvider;
                if (request is Code code) await services.GetRequiredService<AuthService>().RequestOtpAsync(code.Otp, stoppingToken);
                else if (request is Reset reset) await services.GetRequiredService<PasswordService>().ForgotAsync(reset.Forgot, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(ex, "Account email request failed");
            }
            finally
            {
                Interlocked.Increment(ref handled);
            }
        }
    }
}

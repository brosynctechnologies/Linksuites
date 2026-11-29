using System.Text;
using Saas.Application.Courses;
using Saas.Application.School;

namespace Saas.UnitTests;

/// <summary>Pupil picture codes are keyed with the server's media signing key; there is no built-in fallback key.</summary>
public sealed class PupilCodeKeyTests
{
    [Fact]
    public void The_key_is_the_media_signing_key()
    {
        Assert.Equal(Encoding.UTF8.GetBytes("media:a-long-server-secret"), ClassDeviceService.CodeKey(new MediaOptions { SigningKey = "media:a-long-server-secret" }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("media:")]
    public void Without_a_secret_it_refuses_rather_than_use_a_known_key(string key)
    {
        Assert.Throws<InvalidOperationException>(() => ClassDeviceService.CodeKey(new MediaOptions { SigningKey = key }));
    }
}

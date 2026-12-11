using Saas.Domain.Common;

namespace Saas.Domain.Core;

/// <summary>
/// A platform admin's authenticator app (TOTP), one per account. Deliberately not <see cref="AuditedAttribute"/>: the secret must never be
/// copied into audit rows, so its changes are audited by hand (enrolled, turned off, reset) without it.
/// </summary>
public class AdminAuthenticator : Entity
{
    public Guid UserId { get; set; }
    /// <summary>The base32 secret, encrypted with <c>ISecretProtector</c>. Never returned by any API once set up.</summary>
    public required string SecretProtected { get; set; }
    /// <summary>When the admin confirmed it with a code; null while set-up is unfinished (it is not used for sign-in until then).</summary>
    public DateTimeOffset? EnabledAt { get; set; }
    /// <summary>The last time step whose code was accepted. A code for this step or an earlier one is refused, so each code works once.</summary>
    public long LastUsedStep { get; set; }
}

/// <summary>A one-time recovery code for an admin's authenticator, stored as a keyed hash. Ten are issued at a time; each works once.</summary>
public class AdminRecoveryCode : Entity
{
    public Guid UserId { get; set; }
    public required string CodeHash { get; set; }
    public DateTimeOffset? UsedAt { get; set; }
}

/// <summary>Admin console sign-in rules (one settings row).</summary>
public class PlatformSignInSettings
{
    public const int SingletonId = 1;
    public int Id { get; set; } = SingletonId;
    /// <summary>Every admin must use an authenticator app: one without it can only set one up until they have.</summary>
    public bool RequireAuthenticator { get; set; }
    public DateTimeOffset? UpdatedAt { get; set; }
    public Guid? UpdatedByUserId { get; set; }
}

using System.Collections.Concurrent;
using Saas.Application.Care;
using Saas.Application.Common;

namespace Saas.IntegrationTests;

/// <summary>Stands in for Daily's REST API (rooms and meeting tokens), shared by every host of the fixture.</summary>
public sealed class FakeDaily : IDailyClient
{
    public sealed record Room(string Name, string Url, DateTimeOffset ExpiresAt);
    public sealed record Token(string RoomName, DateTimeOffset ExpiresAt, bool IsOwner, string UserName);

    private readonly List<Room> rooms = [];
    public IReadOnlyList<Room> Rooms { get { lock (rooms) return rooms.ToList(); } }
    public ConcurrentDictionary<string, Token> Tokens { get; } = new();
    /// <summary>The next room creation fails as Daily being down would.</summary>
    public bool FailNext { get; set; }

    public Task<DailyRoom> CreateRoomAsync(string name, DateTimeOffset expiresAt, CancellationToken ct)
    {
        if (FailNext)
        {
            FailNext = false;
            throw new ServiceUnavailableException("The video service didn't answer. Try again in a minute.");
        }
        var room = new Room(name, $"https://clinic-test.daily.co/{name}", expiresAt);
        lock (rooms) rooms.Add(room);
        return Task.FromResult(new DailyRoom(room.Name, room.Url));
    }

    private readonly List<string> deleted = [];
    public IReadOnlyList<string> DeletedRooms { get { lock (deleted) return deleted.ToList(); } }
    /// <summary>The next room deletion fails as Daily being down would.</summary>
    public bool FailNextDelete { get; set; }

    public Task DeleteRoomAsync(string name, CancellationToken ct)
    {
        if (FailNextDelete)
        {
            FailNextDelete = false;
            throw new ServiceUnavailableException("The video service didn't answer. Try again in a minute.");
        }
        lock (deleted) deleted.Add(name);
        return Task.CompletedTask;
    }

    public Task<string> CreateTokenAsync(string roomName, DateTimeOffset expiresAt, bool isOwner, string userName, CancellationToken ct)
    {
        var token = $"tok-{Guid.NewGuid():N}";
        Tokens[token] = new Token(roomName, expiresAt, isOwner, userName);
        return Task.FromResult(token);
    }
}

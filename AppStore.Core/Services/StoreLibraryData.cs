using System.Runtime.CompilerServices;
using AppStore.Core.Data;

[assembly: InternalsVisibleTo("AppStore.UnitTests")]

namespace Project.Services;

internal sealed record StoreRow(App App, AppPackage? Package, bool IsOwned, int? UserRating, bool CanManageCatalog = false);
internal sealed record StoreOwnedApp(AppPackage? Package);

internal interface IStoreLibraryData
{
    StoreSessions Sessions { get; }
    Task<decimal?> ReadBalanceAsync(Guid userId, CancellationToken ct);
    Task<List<StoreRow>> ReadStoreAsync(Guid userId, Guid? appId, CancellationToken ct);
    Task<StoreOwnedApp?> ReadOwnedAsync(Guid userId, Guid appId, CancellationToken ct);
    void SaveRating(StoreSession session, Guid appId, int value);
}

internal sealed class StoreSession(Guid userId)
{
    private readonly CancellationTokenSource _ended = new();
    internal Guid UserId { get; } = userId;
    internal CancellationToken Ended => _ended.Token;
    internal void End() => _ended.Cancel();
}

internal sealed class StoreSessions(Guid currentUserId)
{
    // A package failure applies to the whole store, even after switching accounts.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, StorePackageProbe> _probes = new();
    internal StorePackageProbe Packages(string root) => _probes.GetOrAdd(Path.GetFullPath(root), path => new(path));

    private readonly object _gate = new();
    private volatile StoreSession _current = new(currentUserId);
    internal StoreSession Current => _current;

    internal void SetCurrentUser(Guid? userId)
    {
        StoreSession previous;
        lock (_gate)
        {
            previous = _current;
            _current = new StoreSession(userId ?? Guid.Empty);
        }
        previous.End();
    }

    internal void EnsureCurrent(StoreSession session)
    {
        if (!ReferenceEquals(_current, session))
            throw new UnauthorizedAccessException("The store session has changed.");
    }

    internal T Run<T>(StoreSession session, CancellationToken ct, Func<T> action)
    {
        lock (_gate)
        {
            ct.ThrowIfCancellationRequested();
            EnsureCurrent(session);
            return action();
        }
    }
}

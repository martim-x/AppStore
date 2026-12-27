using Project.Services.Packages;

namespace Project.Services;

/// <summary>Per-window operation ownership. The UI thread owns the map; workers only report progress.</summary>
public sealed class StoreOperationTracker
{
    private readonly Dictionary<Guid, Operation> _active = new();

    public bool IsBusy(Guid appId) => _active.ContainsKey(appId);

    public Operation? TryBegin(Guid appId, bool installing = false)
    {
        if (_active.ContainsKey(appId)) return null;
        var operation = new Operation(installing);
        _active.Add(appId, operation);
        return operation;
    }

    public Operation? Installation(Guid appId) =>
        _active.TryGetValue(appId, out var operation) && operation.IsInstallation ? operation : null;

    public IEnumerable<KeyValuePair<Guid, Operation>> Installations =>
        _active.Where(pair => pair.Value.IsInstallation);

    public void CancelInstallations()
    {
        foreach (var pair in Installations.ToArray()) pair.Value.Cancel();
    }

    public void End(Guid appId, Operation operation)
    {
        if (!_active.TryGetValue(appId, out var current) || !ReferenceEquals(current, operation)) return;
        _active.Remove(appId);
        operation.Dispose();
    }

    public sealed class Operation : IProgress<PackageInstallProgress>, IDisposable
    {
        private readonly CancellationTokenSource? _cancellation;
        private double _percent;
        private bool _finished;

        internal Operation(bool installing) => _cancellation = installing ? new CancellationTokenSource() : null;
        public bool IsInstallation => _cancellation is not null;
        public bool CanCancel => !_finished && _cancellation is { IsCancellationRequested: false };
        public CancellationToken CancellationToken => _cancellation?.Token ?? System.Threading.CancellationToken.None;
        public double Percent => Volatile.Read(ref _percent);
        public void Cancel() { if (CanCancel) _cancellation!.Cancel(); }
        public void Finish(bool succeeded)
        {
            if (succeeded) Volatile.Write(ref _percent, 100);
            _finished = true;
        }

        public void Report(PackageInstallProgress progress)
        {
            if (progress.TotalUnpackedBytes > 0)
                Volatile.Write(ref _percent, Math.Clamp(
                    100d * progress.UnpackedBytes / progress.TotalUnpackedBytes, 0, 100));
        }

        public void Dispose() => _cancellation?.Dispose();
    }
}

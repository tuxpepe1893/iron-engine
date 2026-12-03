namespace Iron.HotReload;

public sealed class ReloadTransaction : IDisposable
{
    private readonly List<(IReloadRoot Root, object? Before, object? After)> _roots = new();
    private bool _committed;
    private bool _disposed;
    private bool _attempted;
    private bool _prepared;

    public void Prepare(IEnumerable<IReloadRoot> roots, MigrationContext context)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_attempted || _prepared)
            throw new InvalidOperationException("Transaction was already prepared or attempted.");
        _attempted = true;
        var staged = new List<(IReloadRoot, object?, object?)>();
        foreach (var root in roots)
        {
            var before = root.Read();
            staged.Add((root, before, context.Migrate(before, root.Name)));
        }
        _roots.AddRange(staged);
        _prepared = true;
        _attempted = false;
    }

    public void Stage(IReloadRoot root, object? candidate)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_prepared || _attempted)
            throw new InvalidOperationException("Stage roots after preparation and before commit.");
        _roots.Add((root, root.Read(), candidate));
    }

    public void Commit()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_attempted || !_prepared)
            throw new InvalidOperationException("Transaction can only be committed once.");
        _attempted = true;
        // Verify all roots before performing any writes.
        foreach (var entry in _roots)
            if (!SameValue(entry.Root.Read(), entry.Before))
                throw new ReloadRejectedException(entry.Root.Name, "root changed while reload was being prepared");
        var last = -1;
        try
        {
            for (var i = 0; i < _roots.Count; i++)
            {
                last = i; // Include a root whose Write mutates and then throws.
                _roots[i].Root.Write(_roots[i].After);
            }
            _committed = true;
        }
        catch (Exception failure)
        {
            var failures = new List<Exception> { failure };
            for (var i = last; i >= 0; i--)
            {
                try { _roots[i].Root.Write(_roots[i].Before); }
                catch (Exception rollback) { failures.Add(rollback); }
            }
            if (failures.Count > 1)
                throw new AggregateException("Reload rollback failed; stop managed execution.", failures);
            throw;
        }
    }

    private static bool SameValue(object? current, object? before)
    {
        if (ReferenceEquals(current, before)) return true;
        if (current == null || before == null || current.GetType() != before.GetType()) return false;
        var type = current.GetType();
        return (type.IsPrimitive || type.IsEnum || current is decimal or DateTime or DateTimeOffset or TimeSpan or Guid)
            && current.Equals(before);
    }

    public void Notify(Action<Exception> reportError)
    {
        if (!_committed || _disposed)
            throw new InvalidOperationException("Only a committed transaction can notify.");
        foreach (var value in _roots.Select(r => r.After).Distinct(ReferenceEqualityComparer.Instance))
        {
            if (value is not IReloadNotification notification) continue;
            try { notification.OnReloaded(); }
            catch (Exception exception) { reportError(exception); }
        }
    }

    public void Dispose()
    {
        _roots.Clear(); // Do not retain outgoing assemblies through the rollback journal.
        _disposed = true;
    }
}

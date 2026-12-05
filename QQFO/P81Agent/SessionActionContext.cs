namespace QQFO.P81;

internal sealed class SessionActionContext(Guid sessionId, Character character, long controllerHwnd,
    long roleGeneration, long sceneGeneration, Func<bool> stopping)
{
    private readonly Stack<IDisposable> _resources = new();
    private bool _closed;

    internal Guid SessionId { get; } = sessionId;
    internal Character Character { get; } = character;
    internal long ControllerHwnd { get; } = controllerHwnd;
    internal long RoleGeneration { get; } = roleGeneration;
    internal long SceneGeneration { get; } = sceneGeneration;
    internal bool IsStopping() => stopping();

    // Ownership transfers on return. The action callback must join work using these resources before it exits.
    internal T Own<T>(T resource) where T : class, IDisposable
    {
        ArgumentNullException.ThrowIfNull(resource);
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_resources.Any(existing => ReferenceEquals(existing, resource)))
            throw new InvalidOperationException("The action already owns this resource.");
        _resources.Push(resource);
        return resource;
    }

    internal bool ReleaseResources()
    {
        _closed = true;
        var success = true;
        while (_resources.TryPop(out var resource))
        {
            try { resource.Dispose(); }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                success = false;
            }
        }
        return success;
    }
}

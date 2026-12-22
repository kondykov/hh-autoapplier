using System.Collections.Concurrent;

namespace HhAutoApplier.Application.Llm;

// Одно досье одной компании за раз (#189): повторный клик или вторая вкладка не платят за тот же поиск.
// Один экземпляр api: отметки в памяти процесса
public sealed class OrganizationResearchGate
{
    private readonly ConcurrentDictionary<(Guid, string), byte> _running = new();

    // null — такое досье уже собирается
    public IDisposable? TryEnter(Guid userId, string key) =>
        _running.TryAdd((userId, key), 0) ? new Release(_running, (userId, key)) : null;

    private sealed class Release(ConcurrentDictionary<(Guid, string), byte> running, (Guid, string) key) : IDisposable
    {
        public void Dispose() => running.TryRemove(key, out _);
    }
}

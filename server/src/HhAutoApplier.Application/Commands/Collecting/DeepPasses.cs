using System.Collections.Concurrent;

namespace HhAutoApplier.Application.Commands.Collecting;

// Когда длинная выдача поиска листалась по частям (#161). По частям — в несколько раз больше запросов к источнику, а новые вакансии
// и так наверху обычной выдачи, поэтому не чаще раза в сутки на поиск. В памяти: после перезапуска сервера проход повторится
public class DeepPasses(TimeProvider clock)
{
    public static readonly TimeSpan Every = TimeSpan.FromHours(24);

    private readonly ConcurrentDictionary<(string Source, int Search), DateTimeOffset> _started = new();

    // Отметка — в начале прохода: после капчи посередине следующий час не должен начать то же самое снова
    public bool TryStart(string source, int search)
    {
        var now = clock.GetUtcNow();
        if (_started.TryGetValue((source, search), out var last) && now - last < Every)
            return false;

        _started[(source, search)] = now;
        return true;
    }

    public void Clear() => _started.Clear();
}

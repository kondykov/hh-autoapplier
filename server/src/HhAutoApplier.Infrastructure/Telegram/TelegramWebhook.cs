using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using HhAutoApplier.Application.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Telegram.Bot;
using Telegram.Bot.Types;

namespace HhAutoApplier.Infrastructure.Telegram;

// Очередь обновлений webhook (#145): запрос Telegram завершается сразу, разбирает очередь TelegramHostedService.
// Очередь — в памяти: принятое, но не обработанное до остановки сервера теряется
public class TelegramWebhook(IOptions<TelegramOptions> options, ILogger<TelegramWebhook> logger) : ITelegramWebhook
{
    private const int Capacity = 1000;

    private readonly Channel<Update> _queue = Channel.CreateBounded<Update>(Capacity);

    // Последние принятые update_id: Telegram повторяет запрос, если не дождался ответа, — второй раз кнопка сработать не должна
    private readonly HashSet<int> _seen = [];

    private readonly Queue<int> _seenOrder = new();

    private readonly Lock _lock = new();

    public bool IsEnabled => options.Value.UseWebhook;

    public bool IsTrusted(string? secret) =>
        secret is not null && options.Value.WebhookSecret is { Length: > 0 } expected
        && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(expected));

    public bool TryAccept(string json)
    {
        Update? update;
        try
        {
            update = JsonSerializer.Deserialize<Update>(json, JsonBotAPI.Options);
        }
        catch (JsonException e)
        {
            // Повтор не поможет, а отказ задержал бы следующие обновления: запрос принят, обновление пропущено
            logger.LogError("Telegram: обновление webhook не разобрано — {Message}", e.Message);
            return true;
        }

        if (update is null)
            return true;

        lock (_lock)
        {
            if (_seen.Contains(update.Id))
                return true;
            if (!_queue.Writer.TryWrite(update))
                return false;

            _seen.Add(update.Id);
            _seenOrder.Enqueue(update.Id);
            if (_seenOrder.Count > Capacity)
                _seen.Remove(_seenOrder.Dequeue());
            return true;
        }
    }

    public IAsyncEnumerable<Update> ReadAllAsync(CancellationToken ct) => _queue.Reader.ReadAllAsync(ct);
}

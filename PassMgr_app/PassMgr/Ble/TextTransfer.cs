using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PassMgr.Ble;

public sealed record TextTransferChunk(IReadOnlyList<QuickActionStep> Steps, int SourceLength);
public sealed record TextTransferCapabilities(int Extension, int MaxTextBytes, int MaxActions, int MaxCommandBytes,
    IReadOnlySet<string> Keys, IReadOnlySet<string> Modifiers, bool SupportsShortcuts, int MaxDelayMs)
{
    public int MaxKeysPerChunk { get; init; } = TextTransfer.MaximumKeysPerChunk;
}

public static class TextTransfer
{
    // At 100 ms per key, a request occupies the keyboard for at most about two seconds.
    public const int MaximumKeysPerChunk = 20;

    public static ParsedTextTransfer AppendEnter(ParsedTextTransfer parsed, int sourceLength)
    {
        var lastKey = parsed.Items.LastOrDefault(item => item.Step.Type != QuickActionStepType.Delay)?.Step;
        if (lastKey is not null &&
            lastKey.Type is QuickActionStepType.Key or QuickActionStepType.Shortcut &&
            lastKey.Key == "ENTER")
            return parsed;
        var items = parsed.Items.ToList();
        items.Add(new TextTransferItem(new QuickActionStep(QuickActionStepType.Key, "ENTER"),
            0, sourceLength + 1, IsAppendedEnter: true));
        return new ParsedTextTransfer(items);
    }

    public static IReadOnlyList<TextTransferChunk> Prepare(string text, int extension, int maxTextBytes,
        int maxActions, int maxCommandBytes, bool supportsEnter, bool supportsTab,
        CancellationToken cancellationToken = default)
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);
        if (supportsEnter) keys.Add("ENTER");
        if (supportsTab) keys.Add("TAB");
        return Prepare(TextShortcutParser.Parse(text, false, cancellationToken),
            new TextTransferCapabilities(extension, maxTextBytes, maxActions, maxCommandBytes, keys,
                new HashSet<string>(StringComparer.Ordinal), false, 5000), cancellationToken);
    }

    public static IReadOnlyList<TextTransferChunk> Prepare(ParsedTextTransfer parsed,
        TextTransferCapabilities capabilities, CancellationToken cancellationToken = default)
    {
        if (capabilities.MaxTextBytes < 1 || capabilities.MaxActions < 1 || capabilities.MaxCommandBytes < 1 ||
            capabilities.MaxKeysPerChunk < 1)
            throw new ArgumentException("Dongiel zgłosił nieprawidłowe limity.");
        foreach (var item in parsed.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var step = item.Step;
            if (step.Type == QuickActionStepType.Shortcut &&
                step.Modifiers?.Contains("RALT", StringComparer.Ordinal) == true &&
                !capabilities.Modifiers.Contains("RALT"))
                throw new ArgumentException("Dongiel nie obsługuje modyfikatora RALT. Polskie znaki i skróty z RALT wymagają aktualizacji firmware dongla.");
            if (step.Type is QuickActionStepType.Key or QuickActionStepType.Shortcut &&
                !capabilities.Keys.Contains(step.Key))
                throw new ArgumentException($"Dongiel nie obsługuje klawisza {step.Key} (poz. {item.Position}).");
            if (step.Type == QuickActionStepType.Shortcut &&
                (capabilities.Extension < 2 || !capabilities.SupportsShortcuts ||
                 step.Modifiers is null || step.Modifiers.Any(m => !capabilities.Modifiers.Contains(m))))
                throw new ArgumentException($"Dongiel nie obsługuje tego skrótu (poz. {item.Position}).");
            if (step.Type == QuickActionStepType.Delay &&
                (capabilities.Extension < 1 || step.DelayMs > capabilities.MaxDelayMs))
                throw new ArgumentException($"Dongiel nie obsługuje tego opóźnienia (poz. {item.Position}).");
        }

        var result = new List<TextTransferChunk>();
        var steps = new List<QuickActionStep>();
        var sourceLength = 0;
        var keys = 0;
        void Flush()
        {
            if (steps.Count == 0) return;
            result.Add(new TextTransferChunk(steps.ToArray(), sourceLength));
            steps.Clear();
            sourceLength = 0;
            keys = 0;
        }

        foreach (var item in parsed.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var step = item.Step;
            if (step.Type == QuickActionStepType.Delay || item.IsAppendedEnter) Flush();
            while (true)
            {
                var candidate = new List<QuickActionStep>(steps);
                if (step.Type == QuickActionStepType.Text && candidate.Count > 0 &&
                    candidate[^1].Type == QuickActionStepType.Text)
                    candidate[^1] = candidate[^1] with { Text = candidate[^1].Text + step.Text };
                else
                    candidate.Add(step);
                var textSteps = candidate.Where(s => s.Type == QuickActionStepType.Text).ToArray();
                var candidateKeys = keys + (step.Type == QuickActionStepType.Delay ? 0 : 1);
                if (candidate.Count <= capabilities.MaxActions && candidateKeys <= capabilities.MaxKeysPerChunk &&
                    textSteps.Length <= 1 && (textSteps.Length == 0 || textSteps[0].Text.Length <= capabilities.MaxTextBytes) &&
                    Protocol.TextCommand(uint.MaxValue, candidate, capabilities.Extension).Length <= capabilities.MaxCommandBytes)
                {
                    steps = candidate;
                    sourceLength += item.SourceLength;
                    keys = candidateKeys;
                    break;
                }
                if (steps.Count == 0)
                    throw new ArgumentException($"Limit połączenia BLE jest zbyt mały dla akcji na pozycji {item.Position}.");
                Flush();
            }
            if (step.Type == QuickActionStepType.Delay) Flush();
        }
        Flush();
        return result;
    }

    public static async Task SendAsync(IReadOnlyList<TextTransferChunk> chunks,
        Func<TextTransferChunk, Task> send, IProgress<int> progress, CancellationToken cancellationToken)
    {
        var sent = 0;
        foreach (var chunk in chunks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await send(chunk);
            sent += chunk.SourceLength;
            progress.Report(sent);
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    public static async Task WithTemporaryIntervalAsync(bool changeInterval,
        Func<Task> apply, Func<Task> send, Func<Task> restore)
    {
        try
        {
            if (changeInterval) await apply();
            await send();
        }
        finally
        {
            if (changeInterval) await restore();
        }
    }

    public static async Task<string> WaitForReplyAsync(Task<string> reply, Func<CancellationToken, Task>? cancel,
        TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var deadline = new CancellationTokenSource(timeout);
        var timedOut = Task.Delay(Timeout.InfiniteTimeSpan, deadline.Token);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = cancellationToken.Register(() => stopped.TrySetResult());
        try
        {
            var completed = await Task.WhenAny(reply, stopped.Task, timedOut);
            Exception? cancelError = null;
            if (completed == stopped.Task && !reply.IsCompleted && !deadline.IsCancellationRequested && cancel is not null)
            {
                try { await cancel(deadline.Token); }
                catch (Exception ex) when (ex is InvalidOperationException or TimeoutException)
                {
                    cancelError = ex;
                }
            }

            if (deadline.IsCancellationRequested ||
                (!reply.IsCompleted && await Task.WhenAny(reply, timedOut) == timedOut))
                throw new TimeoutException("Brak odpowiedzi dongla przez 30 sekund.");
            var result = await reply;
            if (cancelError is not null)
                throw new InvalidOperationException("Nie udało się wysłać anulowania bieżącego fragmentu.", cancelError);
            return result;
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            throw new TimeoutException("Brak odpowiedzi dongla przez 30 sekund.");
        }
        finally
        {
            deadline.Cancel();
        }
    }
}

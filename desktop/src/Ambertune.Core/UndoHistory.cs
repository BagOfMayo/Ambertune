namespace Ambertune.Core;

/// <summary>
/// One change that can be taken back. <see cref="Undo"/> does it and returns the message to show (for example "Put
/// “Ocean Drive” back in “Road trip”").
/// </summary>
public sealed class UndoStep(string description, Func<Task<string>> undo)
{
    /// <summary>What the change was, for a tooltip or a list ("Remove 2 songs from “Road trip”").</summary>
    public string Description { get; } = description;

    public Func<Task<string>> Undo { get; } = undo;

    public override string ToString() => Description;
}

/// <summary>
/// The changes that can be undone, newest last (Ctrl+Z takes back the newest; a toast's Undo button its own change).
/// Only the newest <see cref="Limit"/> are kept. One undo runs at a time. Use from the UI thread.
/// </summary>
public sealed class UndoHistory(int limit = 50)
{
    private readonly List<UndoStep> _steps = [];
    private bool _running;

    public int Limit { get; } = limit;

    public event EventHandler? Changed;

    public IReadOnlyList<UndoStep> Steps => _steps;

    public bool CanUndo => _steps.Count > 0 && !_running;

    public UndoStep? Latest => _steps.Count > 0 ? _steps[^1] : null;

    public UndoStep Add(string description, Func<Task<string>> undo)
    {
        var step = new UndoStep(description, undo);
        _steps.Add(step);
        if (_steps.Count > Limit)
        {
            _steps.RemoveAt(0);
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return step;
    }

    /// <summary>
    /// Takes back <paramref name="step"/> (the newest change when null) and forgets it. Returns its message, or null
    /// when there is nothing to undo, the step was undone already, or another undo is running. An exception from the
    /// step is passed on (the step is forgotten either way: it may have been half done).
    /// </summary>
    public async Task<string?> UndoAsync(UndoStep? step = null)
    {
        step ??= Latest;
        if (step is null || _running || !_steps.Remove(step))
        {
            return null;
        }

        _running = true;
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            return await step.Undo();
        }
        finally
        {
            _running = false;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Clear()
    {
        _steps.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }
}

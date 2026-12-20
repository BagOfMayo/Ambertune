using System.IO;
using Microsoft.Data.Sqlite;
using Ambertune.Core;

namespace Ambertune.App.Services;

/// <summary>
/// Undo from the user's side: a change that can be taken back shows its toast with an Undo button and is remembered,
/// so Ctrl+Z takes back the newest changes one by one. Covers removing songs from a playlist or the queue (and Clear
/// queue), adding songs to a playlist, likes, song info edits (and the renames that came with them), and renaming or
/// deleting a playlist.
/// </summary>
public sealed class UndoActions(NotificationService notifications)
{
    public UndoHistory History { get; } = new();

    /// <summary>A change was made: shows <paramref name="message"/> with an Undo button and remembers how to take it back.</summary>
    /// <param name="description">What the change was ("Remove 2 songs from “Road trip”").</param>
    /// <param name="undo">Takes the change back; returns the message to show then.</param>
    public UndoStep Done(string message, string description, Func<Task<string>> undo)
    {
        var step = History.Add(description, undo);
        notifications.Show(message, actionText: "Undo", action: () => UndoAsync(step));
        return step;
    }

    /// <inheritdoc cref="Done(string, string, Func{Task{string}})"/>
    public UndoStep Done(string message, string description, Func<string> undo) =>
        Done(message, description, () => Task.FromResult(undo()));

    /// <summary>Takes back <paramref name="step"/>, or the newest change (Ctrl+Z), and says what happened.</summary>
    public async Task UndoAsync(UndoStep? step = null)
    {
        if (step is null && History.Latest is null)
        {
            notifications.Show("Nothing to undo.");
            return;
        }

        try
        {
            if (await History.UndoAsync(step) is { } message)
            {
                notifications.Show(message);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException or InvalidOperationException)
        {
            Log.Error($"Undoing \"{step?.Description ?? "the last change"}\" failed.", ex);
            notifications.Show($"Couldn't undo that: {ex.Message}", isError: true);
        }
    }
}

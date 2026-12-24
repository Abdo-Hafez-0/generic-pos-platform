using System.Text.Json;
using System.Text.Json.Serialization;
using Client.Host.Hosting;
using Client.Updater.Application;
using Microsoft.Extensions.Logging;
using Platform.Application.Modules;

namespace Client.Updater.Infrastructure;

/// <summary>What became of the shop's data when a new version could not prepare it.</summary>
public enum DataUpdateFailure
{
    /// <summary>The data is as it was before the update and the previous version is active again: restart through the launcher.</summary>
    WentBack = 1,

    /// <summary>The data is as it was; there is no previous version to go back to (a new installation was put over the old one).</summary>
    DataPutBack = 2,

    /// <summary>The data could not be put back yet. The safe copy is kept and the next start tries again before anything else.</summary>
    DataNotPutBack = 3,

    /// <summary>PKG-03b: a newer version already changed the data (an older installer was used). Nothing was touched.</summary>
    DataIsNewer = 4
}

/// <summary>Stops the start: the desktop says what happened in plain words and, after <see cref="DataUpdateFailure.WentBack"/>, restarts.</summary>
public sealed class DataUpdateException(DataUpdateFailure failure, string message, Exception? inner = null) : Exception(message, inner)
{
    public DataUpdateFailure Failure { get; } = failure;
}

/// <summary>The healthy-start side of <see cref="DataUpdateStep"/>.</summary>
public interface IDataUpdateGuard
{
    /// <summary>
    /// Called when the first window is shown, BEFORE anyone can work: from then on the data is never put back automatically, because that
    /// would lose sales. Never throws.
    /// </summary>
    void MarkHealthy();
}

/// <summary>
/// PKG-02: the first start of a new version changes the shop's data for it - before anything opens the database and before anyone can work:
///   1. ask every module what its version still has to change (nothing in almost every start: then this step ends here);
///   2. copy the whole database (a restore point) and write down that a data update is running;
///   3. let each module change its own tables;
///   4. if anything fails, put the copy back and make the previous version active again. No sale can be lost: none was possible since the copy.
/// A start that was cut off (a power cut) is recognised by the note: the copy is put back first, then the update is tried once more. When
/// the changed data is fine but the new version never reaches its first window, the same way back is taken after the usual number of
/// starts. Once the first window was shown (<see cref="MarkHealthy"/>) nothing is ever put back automatically.
/// Runs after a confirmed backup restore was put in place (<see cref="Order"/>), so older data from a backup is prepared the same way.
/// </summary>
public sealed class DataUpdateStep(
    string databasePath,
    UpdateStore store,
    IDataSafeguard safeguard,
    IEnumerable<IModuleMigrator> migrators,
    IUpdateService updates,
    UpdaterOptions options,
    TimeProvider clock,
    ILogger<DataUpdateStep> logger) : IStartupPreparation, IDataUpdateGuard
{
    /// <summary>A data update that was cut off this often is given up: the previous version comes back.</summary>
    private const int MaxAttempts = 2;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public int Order => 100;

    public string NotePath => Path.Combine(store.RestoreDir, "data-update.json");

    public async Task PrepareAsync(CancellationToken cancellationToken = default)
    {
        var note = ReadNote();
        if (note is { State: NoteState.Running })
        {
            logger.LogError("The data update started {At} was cut off (attempt {Attempt}); the data is put back first.", note.StartedAt, note.Attempts);
            await PutBackAsync(note);
            if (note.Attempts >= MaxAttempts && updates.RunsUnfinishedUpdate) await GiveUpAsync("The data update was cut off twice.", null, note.RestorePoint);
        }
        else if (note is { State: NoteState.WaitingForHealthyStart })
        {
            if (!updates.RunsUnfinishedUpdate)
            {
                DeleteNote();   // confirmed, or another version runs now: there is nothing left to go back from
            }
            else if (note.Starts >= options.MaxStartupAttempts)
            {
                logger.LogError("The new version changed the data but never started properly ({Starts} starts); going back.", note.Starts);
                await PutBackAsync(note);
                await GiveUpAsync("The new version never started properly.", null, note.RestorePoint);
            }
            else
            {
                WriteNote(note with { Starts = note.Starts + 1 });
            }
        }

        if (!File.Exists(databasePath)) return;   // a new shop: the modules create their tables themselves

        await RefuseNewerDataAsync(cancellationToken);

        var pending = new List<(IModuleMigrator Migrator, IReadOnlyList<string> Changes)>();
        foreach (var migrator in migrators)
            if (await migrator.GetPendingAsync(cancellationToken) is { Count: > 0 } changes)
                pending.Add((migrator, changes));

        if (pending.Count == 0)
        {
            if (note is { State: NoteState.Running }) DeleteNote();
            return;
        }

        await UpdateDataAsync(pending, note is { State: NoteState.Running } ? note : null);
    }

    /// <summary>
    /// PKG-03b: this version must not work on data a newer one has changed: it could write what the newer one cannot read, or lose what it does
    /// not know. The exception is an update that said the version before it still fits its data (going back from it is allowed).
    /// </summary>
    private async Task RefuseNewerDataAsync(CancellationToken cancellationToken)
    {
        var known = migrators.SelectMany(m => m.Known).ToHashSet(StringComparer.Ordinal);
        if (known.Count == 0) return;
        foreach (var migrator in migrators)
        {
            var unknown = (await migrator.GetAppliedAsync(cancellationToken)).Where(change => !known.Contains(change)).ToList();
            if (unknown.Count == 0) continue;
            if (updates.OlderVersionFitsTheData)
            {
                logger.LogWarning("The data has changes this version does not know ({Changes}); the update that made them allows it.", string.Join(", ", unknown));
                return;
            }

            throw new DataUpdateException(DataUpdateFailure.DataIsNewer, $"The data was changed by a newer version: {string.Join(", ", unknown)}.");
        }
    }

    private async Task UpdateDataAsync(List<(IModuleMigrator Migrator, IReadOnlyList<string> Changes)> pending, Note? cutOff)
    {
        // Not cancellable from here: half a data update is the one state nobody may be left in.
        store.EnsureDirectories();
        string copy;
        if (cutOff is not null)
        {
            copy = cutOff.RestorePoint;   // just put back: it is the data as it is now
        }
        else
        {
            var made = await safeguard.CreateRestorePointAsync(Guid.NewGuid(), CancellationToken.None);
            if (made.IsFailure) await GiveUpAsync("The copy of the shop's data could not be made: " + made.Error.Description, null);
            copy = made.Value;
        }

        var note = new Note(NoteState.Running, copy, clock.GetUtcNow(), (cutOff?.Attempts ?? 0) + 1, 0);
        try
        {
            WriteNote(note);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await GiveUpAsync("The data update could not be written down, so it was not started.", ex, copy);   // nothing changed yet
        }

        foreach (var (migrator, changes) in pending)
        {
            logger.LogInformation("Updating the data of {Module}: {Changes}.", migrator.ModuleId, string.Join(", ", changes));
            try
            {
                await migrator.MigrateAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "The data of {Module} could not be updated; the data is put back.", migrator.ModuleId);
                await PutBackAsync(note);
                await GiveUpAsync($"The data of '{migrator.ModuleId}' could not be updated.", ex, copy);
            }
        }

        // The way back stays open until the first window is shown - when there is a previous version to go back to.
        if (updates.RunsUnfinishedUpdate)
        {
            updates.RecordDataUpdate([.. pending.Select(p => p.Migrator.ModuleId.Value)], copy);
            WriteNote(note with { State = NoteState.WaitingForHealthyStart, Starts = 1 });
        }
        else
        {
            DeleteNote();
            DirectoryCleanup.DeleteQuietly(Path.GetDirectoryName(copy)!);
        }

        logger.LogInformation("The shop's data was updated for this version ({Modules}).", string.Join(", ", pending.Select(p => p.Migrator.ModuleId)));
    }

    public void MarkHealthy()
    {
        try
        {
            if (ReadNote() is { State: NoteState.WaitingForHealthyStart }) DeleteNote();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogCritical(ex, "The note of the data update could not be removed: {Path}.", NotePath);
        }
    }

    private async Task PutBackAsync(Note note)
    {
        var restored = await safeguard.RestoreAsync(note.RestorePoint, CancellationToken.None);
        if (restored.IsSuccess) return;

        logger.LogCritical("The data could not be put back from {Copy}: {Error}", note.RestorePoint, restored.Error.Description);
        throw new DataUpdateException(DataUpdateFailure.DataNotPutBack, $"The data could not be put back from '{note.RestorePoint}': {restored.Error.Description}");
    }

    /// <summary>The data is as it was. Makes the previous version active again if there is one; always ends the start.</summary>
    private async Task GiveUpAsync(string reason, Exception? cause, string? usedCopy = null)
    {
        var undone = await updates.UndoUnfinishedAsync(reason + " The shop's data was put back as it was before the update.");
        DeleteNote();   // after the pointer switch: a crash in between only repeats the steps above
        if (usedCopy is not null) DirectoryCleanup.DeleteQuietly(Path.GetDirectoryName(usedCopy)!);   // it is the data itself again
        throw new DataUpdateException(undone.Count > 0 ? DataUpdateFailure.WentBack : DataUpdateFailure.DataPutBack, reason, cause);
    }

    private enum NoteState { Running = 1, WaitingForHealthyStart = 2 }

    private sealed record Note(NoteState State, string RestorePoint, DateTimeOffset StartedAt, int Attempts, int Starts);

    private Note? ReadNote()
    {
        if (!File.Exists(NotePath)) return null;
        try
        {
            return JsonSerializer.Deserialize<Note>(File.ReadAllText(NotePath), Json);
        }
        catch (JsonException ex)
        {
            // It is written whole or not at all, so this is not a cut-off update: an unreadable note must not close the shop.
            logger.LogCritical(ex, "The note of the data update cannot be read and is ignored: {Path}.", NotePath);
            return null;
        }
    }

    private void WriteNote(Note note)
    {
        var temporary = NotePath + ".tmp";
        using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(file, note, Json);
            file.Flush(flushToDisk: true);   // the note must be on disk before the data changes
        }

        File.Move(temporary, NotePath, overwrite: true);
    }

    private void DeleteNote() => File.Delete(NotePath);
}

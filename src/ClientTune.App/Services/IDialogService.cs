using ClientTune.Core;

namespace ClientTune.App.Services;

public sealed record ConfirmationRow(string Title, string Path, string TierLabel, string Consequence, string? Note);

public interface IDialogService
{
    string? PickFolder(string? initialDirectory, string title);
    void ShowMessage(string title, string message);
    bool ConfirmClean(string title, string summary, IReadOnlyList<ConfirmationRow> rows, bool requiresAcknowledge);
    bool ConfirmRiskyItem(ConfirmationRow row);
    bool ConfirmPermanentDelete(string title, string message);
    bool AskAlternate(string title, string message);
}


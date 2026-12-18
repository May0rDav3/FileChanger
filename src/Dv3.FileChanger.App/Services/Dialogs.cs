using System.Windows;
using Dv3.FileChanger.App.Views;

namespace Dv3.FileChanger.App.Services;

/// <summary>Themed replacements for MessageBox.</summary>
public static class Dialogs
{
    private static Window? Owner => Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;

    private static MessageDialog Show(string title, string message, DialogKind kind, (string, string, bool)[] buttons,
        string? detail = null, string? check = null, string? input = null)
    {
        var dlg = new MessageDialog(title, message, kind, buttons, detail, check, input);
        var owner = Owner;
        if (owner is not null && owner != dlg && owner.IsVisible) dlg.Owner = owner;
        else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        dlg.ShowDialog();
        return dlg;
    }

    public static void Info(string title, string message, string? detail = null) =>
        Show(title, message, DialogKind.Info, new[] { ("OK", "ok", true) }, detail);

    public static void Success(string title, string message, string? detail = null) =>
        Show(title, message, DialogKind.Success, new[] { ("Done", "ok", true) }, detail);

    public static void Warning(string title, string message, string? detail = null) =>
        Show(title, message, DialogKind.Warning, new[] { ("OK", "ok", true) }, detail);

    public static void Error(string title, string message, string? detail = null) =>
        Show(title, message, DialogKind.Error, new[] { ("OK", "ok", true) }, detail);

    /// <summary>Returns true when the primary action was chosen.</summary>
    public static bool Confirm(string title, string message, string primary, string? detail = null, DialogKind kind = DialogKind.Question) =>
        Show(title, message, kind, new[] { ("Cancel", "cancel", false), (primary, "ok", true) }, detail).Result == "ok";

    /// <summary>Confirm with a "don't ask again" box. Returns (accepted, dontAskAgain).</summary>
    public static (bool Ok, bool DontAsk) ConfirmWithCheck(string title, string message, string primary, string checkText, string? detail = null)
    {
        var d = Show(title, message, DialogKind.Question, new[] { ("Cancel", "cancel", false), (primary, "ok", true) }, detail, checkText);
        return (d.Result == "ok", d.IsChecked);
    }

    /// <summary>Yes / No / Cancel. Returns "yes", "no" or "cancel".</summary>
    public static string YesNoCancel(string title, string message, string yes, string no) =>
        Show(title, message, DialogKind.Question, new[] { ("Cancel", "cancel", false), (no, "no", false), (yes, "yes", true) }).Result ?? "cancel";

    public static string? Prompt(string title, string message, string initial)
    {
        var d = Show(title, message, DialogKind.Question, new[] { ("Cancel", "cancel", false), ("OK", "ok", true) }, input: initial);
        return d.Result == "ok" ? d.InputText : null;
    }
}

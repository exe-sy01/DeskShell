using System.IO;
using System.Text.RegularExpressions;
using System.Windows;

namespace DeskShell.Services;

internal static class NotificationCode
{
    internal static string? Find(string text)
    {
        if (text.Length > 2048 || !Regex.IsMatch(text, @"\b(?:verification|one[- ]time|security|login|sign[- ]in|authentication|passcode|otp|2fa|verify)\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return null;
        var numbers = Regex.Matches(text, @"\b[0-9]{4,8}\b");
        return numbers.Count == 1 ? numbers[0].Value : null;
    }

    internal static async Task Copy(string value)
    {
        if (App.SensitiveHidden || !App.Settings.CodeActions) return;
        try
        {
            var data = new DataObject();
            data.SetText(value);
            data.SetData("ExcludeClipboardContentFromMonitorProcessing", new MemoryStream([1,0,0,0]));
            Clipboard.SetDataObject(data, true);
            var sequence = ClipboardHistory.GetClipboardSequenceNumber();
            await Task.Delay(TimeSpan.FromMinutes(1));
            if (sequence != 0 && ClipboardHistory.GetClipboardSequenceNumber() == sequence &&
                Clipboard.GetText() == value && ClipboardHistory.GetClipboardSequenceNumber() == sequence)
                Clipboard.Clear();
        }
        catch (System.Runtime.InteropServices.ExternalException) { /* Another app owns the clipboard. */ }
    }
}

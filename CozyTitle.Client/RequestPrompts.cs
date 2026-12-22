namespace CozyTitle.Client;

public enum Prompt { Nothing, OpenWindow, ChatNotice }

/// <summary>
/// Decides when a new permission request may open its window. During combat, cutscenes and duties it waits, and one chat line
/// says so. Closing the window without answering doesn't bring it back until the next start; the request stays in the main window.
/// </summary>
public sealed class RequestPrompts
{
    private readonly HashSet<long> shown = [];
    private bool noticed;

    public Prompt Next(IEnumerable<long> requests, bool busy)
    {
        var anyNew = false;
        foreach (var id in requests)
            if (!shown.Contains(id))
            {
                anyNew = true;
                if (!busy) shown.Add(id);
            }
        if (!busy)
        {
            noticed = false;
            return anyNew ? Prompt.OpenWindow : Prompt.Nothing;
        }
        if (!anyNew || noticed) return Prompt.Nothing;
        noticed = true;
        return Prompt.ChatNotice;
    }
}

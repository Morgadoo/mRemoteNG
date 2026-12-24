namespace mRemoteNG.Core.Settings;

public enum TerminalCursorShape
{
    Block,
    Underline,
    Bar,
}

/// <summary>What a right click in the terminal does.</summary>
public enum TerminalRightClick
{
    /// <summary>Opens the context menu.</summary>
    Menu,

    /// <summary>Copies the selection, or pastes when nothing is selected (PuTTY's way).</summary>
    CopyOrPaste,
}

/// <summary>Where the username, password and domain of a connection that leaves them empty come from.</summary>
public enum EmptyCredentialSource
{
    /// <summary><see cref="AppSettings.DefaultUsername"/>, the default password and domain; blank ones stay empty.</summary>
    Configured,

    /// <summary>The name (and domain) of the user running mRemoteNG.</summary>
    CurrentUser,
}

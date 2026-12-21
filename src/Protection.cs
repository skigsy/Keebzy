using System.Collections.Generic;

// Shared minimum policy. Profiles may add exclusions but never replace these.
internal static class Protection {
    internal static readonly HashSet<string> builtinProtected=new HashSet<string>(new[]{"keebzydesktop","credentialuibroker","consent","logonui","lockapp","winlogon"});
    internal static readonly HashSet<string> passwordApps=new HashSet<string>(new[]{"1password","keepass","keepassxc","bitwarden","dashlane","nordpass","roboform","protonpass","lastpass","keeper","enpass","keepersecurity"});
}

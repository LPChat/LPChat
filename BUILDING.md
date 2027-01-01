# Building LPChat

This is for people who know how to build a program. To use LPChat you don't need any of it: the [README](README.md) says how to install it.

You need Windows, [Node.js](https://nodejs.org) 22 or newer, exactly the [.NET SDK](https://dotnet.microsoft.com/download/dotnet/10.0) that `global.json` names, and the game started once through XIVLauncher: the build takes Dalamud's files from `%AppData%\XIVLauncher\addon\Hooks\dev`. If yours are somewhere else, `DALAMUD_HOME` has to name that folder. LPChat is for Dalamud API 15 (built against 15.0.5.0).

The plugin only starts if it was signed with the key in `packaging\release-key.pem`, and that one is ours. So give your build a key of your own. In PowerShell, in the folder with the source, and with the version from `Directory.Build.props` where `1.0.3` stands:

```
mkdir C:\lpchat-key
del packaging\release-key.pem
node packaging\sign.mjs new-key C:\lpchat-key\key.pem
dotnet build src\LPChat -c Release -o C:\lpchat-build\LPChat-1.0.3\plugin
$env:LPCHAT_RELEASE_KEY = "C:\lpchat-key\key.pem"
node packaging\sign.mjs sign C:\lpchat-build\LPChat-1.0.3
```

In the game, open `/xlsettings` > **Experimental** > **Dev Plugin Locations**, add the full path of the new `LPChat.dll`, press **+**, then save. Switch it on in `/xlplugins` > **Dev Tools** > **Installed Dev Plugins**. Such a build asks for the connection code of a voice server.

`python packaging\build.py` builds, packs and signs it in one go, with the licences of everything that is in it. Copies and changed versions have to keep the notice "Based on LPChat, https://lpchat.app", and can't use the name or the logo. The [LICENSE](LICENSE) says it in full.

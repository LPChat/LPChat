<p align="center"><img src="docs/logo.webp" width="110" alt=""></p>
<h1 align="center">LPChat</h1>
<p align="center"><b>Linking voices together</b><br>Voice chat for FINAL FANTASY XIV: parties, venues, and anyone nearby.</p>
<p align="center"><a href="https://lpchat.app">Website</a> · <a href="https://lpchat.app/discord">Discord</a> · <a href="https://ko-fi.com/lpchat">Ko-fi</a> · <a href="https://lpchat.app/privacy">Privacy</a> · <a href="https://lpchat.app/terms">Terms</a></p>

<p align="center"><img src="docs/venue.webp" width="420" alt="The LPChat window with a venue open, showing its channels and who is inside"> <img src="docs/nearby.webp" width="420" alt="The Nearby page, with a list of the people around you"></p>

## What it does

- **Nearby:** people around you hear you the way they would in the room, clear up close, quieter as you walk away, and muffled from another floor or room of a house.
- **Party:** your party hears you wherever they are.
- **Calls:** ring a contact and talk one to one.
- **Venues and groups:** your own channels and staff, and DJ music in venues. People join with one code.

You can listen to all of them at once, and you choose which one you talk to.

## Install

You need the game through [XIVLauncher](https://goatcorp.github.io/) with Dalamud, and you have to be 18 or older.

1. In the game, type `/xlsettings` and open **Experimental**.
2. Under **Custom Plugin Repositories**, paste this link, press **+**, then save:
   ```
   https://lpchat.app/repo.json
   ```
3. Type `/xlplugins`, search for **LPChat** and install it.
4. Type `/lpc` to open it. The setup takes a minute or two. New to XIVAuth? Do [these steps](https://lpchat.app/#xivauth) first.

Only install LPChat from this link. Copies from anywhere else aren't ours.

## Commands

| Command | What it does |
|---|---|
| `/lpc` | Open or close LPChat. While it is offline: go online again |
| `/lpc mic` | Mic on or off |
| `/lpc deafen` | Deafen on or off |
| `/lpc nearby`, `party`, `venue`, `group` or `call` | Choose who you talk to |
| `/lpc answer`, `/lpc hangup` | Answer or end a call |
| `/lpc leave all` | Leave all voice at once |
| `/lpc panic` | Mic off and everyone silent, right away |

The full list is in **Settings > Commands**.

**Go offline** is in the menu of the word at the top right of the window, and in the right-click menu of the icon in the top bar. Then nothing of LPChat is left on your screen but that icon.

## Privacy and safety

- Other players never see your IP address.
- Your voice is encrypted in transit, but not end-to-end. LPChat never records it.
- We never sell your information or use it for ads.
- You can mute, block or report anyone. They aren't told.
- **Settings > Privacy > Delete my data** removes what we have about your character. Bans, reports, logs and backups stay until their time is over.

What we collect and how long we keep it: [Privacy](https://lpchat.app/privacy).

## Good to know

Third-party tools like this one are against the game's terms of service. Use it at your own risk, and don't talk about it in the game's chat.

LPChat is a free fan project. It isn't connected to Square Enix. FINAL FANTASY XIV is a trademark of Square Enix.

## Help

Ask on [Discord](https://lpchat.app/discord) or write to support@lpchat.app. Found a security problem? Email us instead of posting it in public.

## Code and license

This is the code of the plugin. The voice server isn't part of it.

LPChat is under the [AGPL-3.0](LICENSE), with two additions: copies and changed versions have to say **"Based on LPChat, https://lpchat.app"**, and they can't use the LPChat name or logo. Only the official plugin may connect to our servers.

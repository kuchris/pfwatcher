# PF Watcher

Small Dalamud API 15 development plugin for inspecting Party Finder listings.

## What It Does

- Subscribes to Dalamud `IPartyFinderGui.ReceiveListing`.
- Caches received Party Finder listings in `/pfwatcher`.
- Lets you click a cached listing to open the native Party Finder detail.
- Reads `AgentLookingForGroup.LastViewedListing` for the selected listing when the game has loaded it.
- Displays member content IDs and cached names when `NameCache` can resolve them.

## Current Limitation

Dalamud's public `IPartyFinderListing` exposes host, slots, duty, jobs present, and description, but not every party member name. The member list path depends on the game PF agent detail data being loaded for the selected listing.

Typical test flow:

1. Open Party Finder in game.
2. Open `/pfwatcher`.
3. Press `Request PF Update` or refresh PF in the game UI.
4. Click a listing in PF Watcher.
5. If members do not appear yet, click the listing in the native PF UI and press `Capture Current PF Detail`.

## Build

```powershell
dotnet build PFWatcher.sln
```

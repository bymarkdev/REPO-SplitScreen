# REPO SplitScreen

Local split-screen mod for R.E.P.O. Play with two game instances, choose the screen layout, and use a keyboard and controller separately.

![REPO SplitScreen logo](assets/REPOSplitScreen-logo.svg)

## Features

- Automatically launches a second R.E.P.O. instance and joins the host's LocalMultiplayer lobby.
- Places the two game windows left/right or top/bottom.
- Lets you swap which player appears in each screen position.
- Separates keyboard and controller input while keeping mouse input available.

## Requirements

- Windows and R.E.P.O. (tested with v0.5.4).
- BepInEx 5.4.2305.
- MenuLib 2.6.3, REPOConfig 1.3.0, and LocalMultiplayer 1.6.0.
- Two Photon Cloud App IDs configured through LocalMultiplayer.

Install the mod and its dependencies through a compatible R.E.P.O. mod manager. This folder contains source and project documentation. Compiled DLLs and installers are excluded; attach them as GitHub Release assets if you want to distribute builds.

## Source

The plugin source is in `src/REPOLocalCoopMode.cs`. The standalone setup application and generated binaries are not included in this source-only repository.

## Testing status

A live test confirmed that the second game instance starts, loads the plugin, and joins the host's lobby. Full gameplay and movement with a physical controller still need a separate end-to-end test. Running two game instances requires additional CPU, GPU, and memory.

## License

The original source in this repository is licensed under the MIT License. Game files and third-party dependencies retain their own licenses; see their respective project pages.


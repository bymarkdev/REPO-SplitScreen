# Changelog

## 0.2.1

- Synchronizes layout and screen swap changes from P1's config to P2 while both instances are running, preventing the windows from overlapping when the swap is toggled.
- Logs P2's effective layout and swap state for troubleshooting.

## 0.2.0

- Adds a P1/P2 screen swap setting.
- Makes the top/bottom and left/right layouts available in both the installer and the in-game mod settings.
- Remembers existing split layout, screen swap and input settings when the installer is reopened.
- Applies seat position independently from player identity and input ownership.
- Documents the verified P2 auto-launch and lobby join.

## 0.1.7

- Detects keyboard and mouse bindings by device path so disabling P2 keyboard does not disable mouse bindings in shared Keyboard&Mouse groups.
- Confirms automatic P2 launch and lobby join in a live R.E.P.O. v0.5.4 session.

## 0.1.6

- Removes inherited Doorstop/BepInEx loader variables from the P2 launcher process so the child instance bootstraps its own BepInEx loader.

## 0.1.5

- Launches P2 through a hidden PowerShell Start-Process call, matching the launch path confirmed to initialize Doorstop and BepInEx.

## 0.1.4

- Delays P2 startup briefly after P1 joins Photon so LocalMultiplayer can finish releasing the Steam lobby.

## 0.1.3

- Starts P2 with a direct process launch so Windows applies the Doorstop bootstrap consistently.

## 0.1.2

- Waits until P1 is inside the Photon room before starting P2.
- Keeps mouse bindings available in P2 while isolating its keyboard bindings.
- Raises both borderless split windows above other apps.

## 0.1.1

- Switches R.E.P.O. to windowed mode before placing the two instances.
- Places CO-OP LOCAL beside Tutorial and waits for P2's main menu before joining.

## 0.1.0

- Experimental two-instance local co-op and automatic lobby join.

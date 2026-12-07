# LobbyBeacon

Single-DLL BepInEx 6 (`IL2CPP`, `net6.0`) companion plugin for **Among Us (`2026.9.29` / 18.0+)** that runs a 100% unmodified `+0` vanilla public guide/beacon lobby to advertise a host-only **Endless Host Roles (EHR)** lobby to vanilla players in the official *Find Game* browser.

## How It Works

Because `+25` host-authority modded lobbies are excluded from vanilla *Find Game*, unmodified vanilla clients (PC, mobile, console) can still join via their 6-letter room code. `LobbyBeacon.dll` bundles two modes in a single drop-in DLL with zero extra runtime dependencies:

- **`Publisher` mode** (installed alongside EHR `com.gurge44.endlesshostroles`): Read-only observer of room code, region, status (`InLobby` / `InGame` / `Closed`), player count, max players, and map. Publishes state to `state.json` and/or HTTP `POST /update`.
- **`Beacon` mode** (installed on an unmodded vanilla client): Hosts an unmodified `+0` public vanilla lobby, welcomes joining players via rate-limited `PlayerControl.LocalPlayer.RpcSendChat` (`>= 3.2s`, `<= 100` chars), guards against region mismatches, and optionally rotates AFK slots or auto-rehosts on 10-minute idle timeout.

---

## Setup Guide

### 1. Android AU Launcher + HyperOS Dual Apps (Same Phone)

`LobbyBeacon.dll` is compiled as an `AnyCPU` managed DLL compatible with AU Launcher (`lol.rudyrant.launcher`) and `.NET 10` Android runtime.

1. **Primary AU Launcher (EHR Host):**
   - Enable `EHR.dll` (+ `RudyrantAndroidCompat`), and import & enable `LobbyBeacon.dll`.
   - `LobbyBeacon` auto-detects EHR and starts in **`Publisher`** mode.
   - Because HyperOS Dual Apps isolates `/storage/emulated/0` from `/storage/emulated/999`, Android builds automatically default to loopback HTTP push (`PushUrl = http://127.0.0.1:47821/update`).
2. **Dual App AU Launcher (Vanilla Beacon):**
   - Keep EHR **disabled/not installed** in the Dual App instance, and import & enable `LobbyBeacon.dll`.
   - `LobbyBeacon` auto-detects no EHR and starts in **`Beacon`** mode.
   - Android builds automatically default `HttpListenPort = 47821` with `AllowLanHttp = false` (binding strictly to `127.0.0.1` so it is not exposed on Wi-Fi unless you set a `Token` or enable `AllowLanHttp = true`), receiving state directly over loopback from your primary instance.
3. **Touch HUD:**
   - Tap `[LB: ...]` pill in the top-left corner to expand/collapse the HUD (keyboard `F8` also works).
   - Use **Copy Invite** (`F9`), **Pause/Resume**, **Send Now**, and quick toggles for **AutoPub**, **Rotate**, and **Rehost**.

### 2. Single-PC Setup (Shared Local File)

1. Drop `LobbyBeacon.dll` into `BepInEx/plugins/` on your **EHR client** (e.g. Steam) -> auto-selects **`Publisher`**.
2. Drop `LobbyBeacon.dll` into `BepInEx/plugins/` on your **vanilla client** (e.g. Epic / Microsoft Store) -> auto-selects **`Beacon`**.
3. Both clients default to `%LOCALAPPDATA%\AmongUsLobbyBeacon\state.json` and sync automatically.

### 3. Two-PC / LAN Setup (HTTP Push + Listener)

1. On the **Beacon** PC, edit `BepInEx/config/com.custom.lobbybeacon.cfg`:
   ```ini
   [Sync]
   HttpListenPort = 47821
   Token = your-shared-secret
   ```
2. On the **Publisher** (EHR) PC, edit `BepInEx/config/com.custom.lobbybeacon.cfg`:
   ```ini
   [Sync]
   PushUrl = http://<BEACON-LAN-IP>:47821/update
   Token = your-shared-secret
   ```

### 4. Manual-Only Setup (No Publisher Install Needed)

Install `LobbyBeacon.dll` only on the vanilla **Beacon** client and use in-game local chat commands (intercepted locally, never broadcast):

- `/bcode ABCDEF` — manually lock target room code (overrides file/HTTP until `/bauto`)
- `/bauto` — return to automatic synced state
- `/bstatus open|ingame|closed` — manually set status
- `/bpause` / `/bresume` — pause or resume automated chat announcements
- `/bnow` — queue an immediate announcement (subject to `>= 3.2s` cooldown)
- `/binfo` — display local status summary in chat
- `/bhud` — toggle the HUD overlay

---

## Building & Testing

```bash
dotnet build LobbyBeacon.csproj -c Release
dotnet test tests/LobbyBeacon.Tests/LobbyBeacon.Tests.csproj -c Release
```

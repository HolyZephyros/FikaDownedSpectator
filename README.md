# Fika Downed Spectator

A quality-of-life client plugin for **Fika** that allows players to spectate their teammates in third-person while in the **Downed (bleedout)** state, instead of staring at a static black screen.

![Thumbnail](thumbnail.jpg)

---

## ✨ Features
* **Seamless Spectating while Downed:** Press **`[ V ]`** whenever you are knocked down to switch cameras and watch your teammates fight in real-time.
* **Return to Body Anytime:** Press **`[ V ]`** again to immediately return to your downed body to monitor bleedout or prepare for a teammate's revive.
* **Switch Between Players:** Use **Left Click (LMB) / Right Click (RMB)** to cycle through all alive teammates.
* **Native Tarkov HUD Banner:** Features a clean, tactical top-center banner styled with Tarkov's authentic **Bender** font and color palette (fully scaled for 1080p, 1440p, and 4K displays).
* **Zero Conflicts:** Seamlessly co-exists with Fika without modifying any core multiplayer netcode.

---


---

## 📸 In-Game Screenshots

### Tactical Spectator Banner
![Spectator Banner](screenshots/ss1.png)

### Third-Person Spectator View
![Third-Person Spectator View](screenshots/ss2.png)

## 🎮 Controls (Configurable)
* **`V`** : Toggle Spectate / Return to Downed Body
* **`LMB / RMB`** : Cycle Teammates
* *(All keybinds and banner positions can be customized in the BepInEx Configuration Manager or in `BepInEx/config/com.zephyros.fikadownedspectator.cfg`)*

---

## 📦 Requirements
* **SPT:** 5.0
* **Fika:** 3.0.0+

SPT 5.0 runs the game on IL2CPP, so this version does not load on SPT 4.x. Use 1.0.1 there.

---

## 📥 Installation
1. Download the latest release `.zip` from the Releases page or Forge.
2. Extract the archive.
3. Drag and drop the `BepInEx` folder directly into your SPT root directory.

---

## 🔧 Building
Needs the .NET 10 SDK and an SPT 5.0 install with Fika that has been started once, so that BepInEx has generated `BepInEx\interop`.

```
dotnet build -c Release -p:TarkovDir="<SPT folder with EscapeFromTarkov.exe>"
```

Every build packs `FikaDownedSpectator.zip` next to the project file. Add `-p:DeployToGame=true` to also copy the plugin into the SPT folder. Without `TarkovDir`, an `SPT 5` folder two levels up is used.

---

## 👤 Author
* **Zephyros**

---

## 📄 License
This project is licensed under the MIT License - see the [LICENSE](LICENSE) file for details.

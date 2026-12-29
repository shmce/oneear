# OneEar

Hear your MacBook through the earphones plugged into your Windows PC.

OneEar sends everything the Mac plays to the PC over your own network, where it mixes with the PC's sound. It works well next to [Deskflow](https://github.com/deskflow/deskflow), which shares one keyboard and mouse between computers but does not share sound.

## What you need

- A Mac with macOS 14.2 or newer
- A 64-bit PC with Windows 10 or 11
- Both computers on the same network
- Apple's free command line tools on the Mac
- The [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on the PC, to build the app

## Set up the Mac

1. Install Apple's build tools if you don't have them yet.

   ```bash
   xcode-select --install
   ```

2. Download this project, open Terminal in its folder and build the app. This places OneEar in the Applications folder inside your home folder and opens it.

   ```bash
   bash mac/build.sh
   ```

3. Click the headphones icon in the menu bar to see your pairing code.
4. Choose **Allow** if macOS asks about incoming connections or devices on your local network.

## Set up the PC

1. Open PowerShell in the project folder and build the app.

   ```powershell
   dotnet publish windows/OneEar.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist
   ```

2. Open `dist\OneEar.exe`.
3. Type the pairing code from the Mac and click **Connect**.
4. Play something on the Mac. The first time, macOS asks for permission to record system audio. Choose **Allow**.

The Mac's own speakers are silent while OneEar is connected. They come back when you disconnect.

Closing the PC window keeps OneEar running near the clock. Right-click its icon and choose **Quit** to stop it.

## If something goes wrong

| What you see | What to try |
| --- | --- |
| The PC keeps looking for the Mac | Check that OneEar is open on the Mac and that the pairing code matches. If it still can't find it, type the Mac's network address, shown in System Settings under Network. |
| Connected, but no sound | On the Mac, open System Settings, then Privacy & Security, then Screen & System Audio Recording, and allow OneEar. Then disconnect and connect again on the PC. |
| The Mac says it could not reach the PC | On the Mac, open System Settings, then Privacy & Security, then Local Network, and allow OneEar. |
| macOS asks for permission again after a rebuild | Allow it again. macOS treats each new build as a different app. |
| Crackling | Give it a minute, because OneEar holds more sound in reserve each time the network stalls. A network cable helps the most. |

## How it works

The PC app looks for the Mac on your network and proves that it knows the pairing code. The Mac app then captures the system sound with the audio tap built into macOS and sends it as uncompressed 48 kHz stereo over UDP port 24810, encrypted with a key made from the pairing code. This uses about 2 megabits per second.

The PC keeps a short reserve of sound, starting at 40 milliseconds, to cover uneven network delivery.

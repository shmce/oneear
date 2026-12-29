# OneEar

**One pair of earphones, one mouse and one keyboard for your Windows PC and your MacBook.**

![Animated illustration: the Mac's sound travels to earphones on the PC, the pointer crosses from the PC to the Mac, and text copied on the PC is pasted on the Mac](docs/images/demo.gif)

Apps like Deskflow let two computers share a mouse and keyboard, but the sound stays behind. OneEar brings the Mac's sound along, so you can work across both computers without swapping earphones.

- **Sound:** everything the Mac plays mixes with the PC's own sound.
- **Mouse and keyboard:** push the pointer past the edge of the PC's screen to control the Mac.
- **Copy and paste:** copy text on one computer and paste it on the other.
- **Private:** everything travels encrypted over your own network, with no account or cloud service.

[Download for Windows](https://github.com/shmce/oneear/releases/latest) or go to the setup steps for the [Mac](#set-up-the-mac) and the [PC](#set-up-the-pc).

<img src="docs/images/windows-app.png" width="425" alt="The OneEar window on Windows, with sharing options and connection status">

## How it is built

```mermaid
flowchart LR
    subgraph mac [MacBook]
        capture[System audio tap]
        injector[Pointer and key events]
        macClipboard[Clipboard]
    end
    subgraph pc [Windows PC]
        buffer[Adaptive sound reserve]
        earphones[Earphones]
        hooks[Mouse and keyboard hooks]
        pcClipboard[Clipboard]
    end
    capture -- "Encrypted sound, UDP" --> buffer
    buffer --> earphones
    hooks -- "Encrypted input, TCP" --> injector
    pcClipboard <-- "Encrypted text, TCP" --> macClipboard
```

| Part | Built with |
| --- | --- |
| Windows app | C#, .NET 10, Windows Forms, WASAPI through NAudio, low-level input hooks |
| Mac app | Swift, SwiftUI, Core Audio process taps, Network framework, Core Graphics events |
| Security | A 16-character pairing code, HKDF-SHA256 keys for each connection, AES-256-GCM encryption |

[How it works](#how-it-works) explains the design choices.

## What you need

- A Mac with macOS 14.2 or newer
- A 64-bit PC with Windows 10 or 11
- Both computers on the same network
- Apple's free command line tools on the Mac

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

The first build creates a signing certificate that stays in your Mac's keychain, so macOS keeps OneEar's permissions when you update it. If macOS asks whether codesign may use the key, enter your Mac password and choose **Always Allow**.

## Set up the PC

1. Download OneEar-Windows.zip from the [latest release](https://github.com/shmce/oneear/releases/latest) and extract it to a folder you want to keep it in.
2. Open OneEar.exe. If Windows warns about an unknown publisher, choose **More info**, then **Run anyway**.
3. Type the pairing code from the Mac and click **Connect**.
4. Play something on the Mac. The first time, macOS asks for permission to record system audio. Choose **Allow**.

The Mac's own speakers are silent while OneEar is connected. They come back when you disconnect.

Closing the PC window keeps OneEar running near the clock. Right-click its icon and choose **Quit** to stop it.

To update, quit OneEar this way before you open the new version.

### Build the PC app yourself

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), open PowerShell in the project folder and run this. The app appears in the dist folder.

```powershell
dotnet publish windows/OneEar.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o dist
```

## Share the mouse and keyboard

1. Stop Deskflow or any similar app on both computers, so that only one app moves the pointer between screens.
2. In OneEar on the PC, tick **Use this PC's mouse and keyboard on the Mac** and choose the side where the Mac sits.
3. On the Mac, allow OneEar in System Settings, then Privacy & Security, then Accessibility.
4. Push the pointer past that edge of the PC's screen. Push it back the same way to return.

Press **Ctrl+Alt+Home** to return to the PC at any time. The Windows key works as Command, Alt works as Option, and the volume keys keep controlling the PC.

Sharing pauses while a Windows app that runs as administrator is in front.

## Copy and paste

1. In OneEar on the PC, tick **Copy and paste text between the computers**. Mouse and keyboard sharing must be on.
2. Copy text on one computer, move the pointer to the other and paste.
3. If the Mac asks whether OneEar may paste from other apps, allow it. You can change the answer later in System Settings, then Privacy & Security, then Paste from Other Apps.

OneEar sends text only when the pointer crosses over, and only if you copied something new. It handles plain text up to about 1 MB, and skips content that a password manager has marked as private.

## Start automatically

- On the PC, tick **Start OneEar when I sign in to Windows**. It opens near the clock without showing its window. If you move OneEar.exe, open it once from its new place.
- On the Mac, choose **Open at Login** in the OneEar menu.

The two find each other and reconnect by themselves.

## If something goes wrong

| What you see | What to try |
| --- | --- |
| The PC keeps looking for the Mac | Check that OneEar is open on the Mac and that the pairing code matches. If it still can't find it, type the Mac's network address, shown in System Settings under Network. |
| Connected, but no sound | On the Mac, open System Settings, then Privacy & Security, then Screen & System Audio Recording, and allow OneEar. Then disconnect and connect again on the PC. |
| The Mac says it could not reach the PC | On the Mac, open System Settings, then Privacy & Security, then Local Network, and allow OneEar. |
| The pointer will not cross to the Mac | Read the status at the bottom of the PC window. It says whether the Mac still needs Accessibility access. |
| macOS asks for permission again after an update | Allow it again. If it happens after every update, look for a message about the signing certificate when you run the build script. |
| Crackling | Give it a minute, because OneEar holds more sound in reserve each time the network stalls. A network cable helps the most. |

## How it works

The PC app looks for the Mac on your network and proves that it knows the pairing code. The Mac app then captures the system sound with the audio tap built into macOS and sends it as uncompressed 48 kHz stereo over UDP port 24810, encrypted with a key made from the pairing code. This uses about 2 megabits per second.

The PC keeps a short reserve of sound to cover uneven network delivery. It starts at 40 milliseconds, grows when the network stalls, and shrinks again while part of it goes unused.

Mouse and keyboard messages use a separate encrypted TCP connection on the same port number, because a lost message there could leave a key stuck. If that connection drops, the Mac releases every held key and the PC takes its pointer back.

## License

OneEar is available under the [MIT License](LICENSE).

# DemoStage

Put your phone's live screen inside a clean phone frame on a branded background, ready to share in a video call.

![Choosing a gradient background in the DemoStage launcher, clicking Launch, then the full-screen stage with a phone in the frame, a live background change from the right-click menu, and the phone blanked behind a logo](docs/demo.gif)

The phone screen in the pictures on this page is a made-up sample app. Everything around it is DemoStage.

DemoStage is a small Windows launcher and presentation stage. Android mirroring is built in: DemoStage runs its own small helper on the phone over USB debugging and draws the phone's screen straight into the frame, with your logo, your customer's logo, a background and an optional caption. Nothing is installed on the phone. iPhone mirroring still uses UxPlay's window.

This is a personal project. No support is guaranteed.

## Install

1. **Download DemoStage.** Get `DemoStage-1.0.zip` from the [latest release](https://github.com/GitGibbs123/DemoStage/releases/latest) and unzip it anywhere, such as Documents.
2. **Run `DemoStage.exe`.** The exe is not code-signed, so the first time Windows may show "Windows protected your PC". Click **More info**, then **Run anyway**.

Android mirroring needs only adb, Google's Android USB tool. DemoStage uses one it finds (its own folder, the Android SDK, `PATH`, or a scrcpy folder) and otherwise downloads Google's platform-tools once (about 7 MB) into `%APPDATA%\DemoStage`.

scrcpy is optional. To use it instead of built-in mirroring, unzip it into the DemoStage folder and pick **scrcpy** under More options, Mirroring.

### Built-in mirroring

- The phone sends pictures at exactly the size the stage draws them, so there is no scaling blur and no separate window to line up.
- Click and drag on the phone picture to tap and swipe. The mouse back button is Back and the middle button is Home.
- Recording video and extra scrcpy options need scrcpy for now.

### Build from source

There is nothing to install. Clone the repo and double-click `build.cmd`: it compiles `DemoStage.cs` with the C# compiler that ships with Windows, embeds `server\demostage-server.jar` (the part that runs on the phone) and starts `DemoStage.exe`.

The phone part is Java in `server/src`. GitHub Actions builds it into `server/demostage-server.jar` and commits the jar whenever that source changes, so a Windows build never needs Java or the Android SDK.

### iPhone (optional)

iPhone mirroring uses AirPlay and needs [UxPlay](https://github.com/FDH2/UxPlay). On Windows, install the [uxplay-windows](https://github.com/leapbtw/uxplay-windows/releases) build and run it once. DemoStage looks for it in its own folder, on `PATH`, and in the usual install folders. Without it, the iPhone choice is hidden.

iPhone mirroring is view only, runs over Wi-Fi, and has only been tested with uxplay-windows. Networks that block device discovery (guest Wi-Fi, some VPNs) will stop it working.

## Usage

### First time with an Android phone

1. On the phone: Settings, About phone, tap **Build number** seven times.
2. Settings, System, Developer options, turn on **USB debugging**.
3. Plug the phone into the PC with a data cable, unlock it, and tap **Allow** on the USB debugging prompt.

### Every time

1. Open DemoStage and drop a logo on **Your logo** and **Customer logo**. Both are optional and each has its own Show box.
2. Pick a background: your own two-color gradient or solid color, one of the built-in neutral ones, a color taken from the customer's logo, or your own image.
3. Click **Check phone**, fix anything it flags, then click **Launch**.
4. In your meeting, share the whole screen rather than a single window.

![The DemoStage launcher in its simple view: phone type, customer logo and your logo tiles, background list with two color boxes, saved look, and a Launch button beside a live preview](docs/launcher-simple.png)

Click **Save** to keep a look (logos, background, frame) and pick it again later from **Saved look**. **More options** has frame color, bezel, phone size and position, caption, recording and display choice.

Two fictional logos are in `samples\` if you want something to try.

![The More options view: logo tiles with Show and White card boxes, logo size, background, phone frame and bezel, phone size, display choice, caption, phone position and Android options](docs/launcher-options.png)

### Backgrounds

Gradient and Solid color take your own colors, typed as hex codes or chosen in the color picker. Six neutral backgrounds are built in. Customer color builds a gradient from the main color of the customer's logo, and Image uses a picture of your own.

![All ten backgrounds on the stage, labelled: Gradient, Solid color, Charcoal, Slate, Soft glow, Storm, Mist, Sand, Customer color and Image](docs/backgrounds.png)

![The color picker open over the launcher: a color square, hue strip, twelve quick swatches, a hex box and OK and Cancel buttons, with the preview already showing the new color](docs/color-picker.png)

### On the stage

![The stage: a phone in a black frame in the center, your logo on the left, the customer logo on the right, and a caption under the phone, on a gradient background](docs/stage.png)

Right-click the background to change things without leaving the stage.

![The stage's right-click menu with the Background list open, showing blank, screenshot, phone position, logo, caption, reconnect and full screen commands](docs/stage-menu.png)

Ctrl+Alt+P hides the phone behind your logo, for the moments when something private is on screen.

![The stage with the phone blanked: the phone screen is dark and shows your logo on a white plate](docs/stage-blank.png)

### Keys on the stage

| Key | Action |
|---|---|
| Ctrl+Alt+P | Blank the phone (hide it behind your logo), and bring it back |
| Ctrl+Alt+G | Save a screenshot to `Pictures\DemoStage` |
| F11 | Full screen on and off |
| F5 | Reconnect the phone |
| Esc | Leave full screen |
| Right-click the background | Change background, logos, position or caption live |

### Where things are stored

Settings, saved looks and imported logos live in `%APPDATA%\DemoStage`. Nothing is written to this folder except the build output and a log file.

## Built on

Built-in Android mirroring uses adb from Google's Android platform-tools, downloaded on first use. Optional mirroring apps, **not included**:

- [scrcpy](https://github.com/Genymobile/scrcpy) by Genymobile, licensed under Apache 2.0. Optional for Android.
- [UxPlay](https://github.com/FDH2/UxPlay), licensed under GPL-3.0. Used for iPhone, through the [uxplay-windows](https://github.com/leapbtw/uxplay-windows) build.

DemoStage starts them as separate programs and does not modify or redistribute them.

## License

MIT. See [LICENSE](LICENSE).

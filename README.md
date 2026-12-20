# Translator

A Windows desktop app that turns spoken audio into English text with Whisper running locally. It supports two translation quality settings:

- **Accurate** uses the Medium Whisper model.
- **Fast** uses the Small Whisper model.
- **Live translation** listens continuously and translates speech after pauses.

There is no AI assistant or answer-generation mode. Audio is processed on this computer and is not sent to an online service. Whisper models are downloaded once on first use.

## Requirements

- Windows 10 or 11, 64-bit.
- .NET 10 SDK to run from source.
- A default playback device. A microphone is optional.

## Run

```powershell
dotnet run --project .\src\Translator\Translator.csproj
```

Hold **F8** while speech plays and release it to translate the clip. Enable **Live translation (F10)** to translate continuously at pauses. Select **Accurate** or **Fast** at any time; the selected model is loaded when first needed and then kept in memory.

By default, audio from the speaker and microphone is combined. Choose Speaker or Microphone if you only want one source. Results show the English translation and detected source language. Use Copy all to copy the displayed translations when needed.

Settings and downloaded models are stored under `%LOCALAPPDATA%\Translator`. The first start downloads the selected Whisper model (Medium is roughly 500 MB); live mode also downloads a small speech-detection model.

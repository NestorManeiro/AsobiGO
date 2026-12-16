# AsobiGO

Learn Japanese by playing GBA games. Load your ROM and play: the app extracts the game's exact text as it is drawn, with no screen OCR, and gives you furigana, the meaning of each word, its JLPT level and vocabulary to review.

![AsobiGO appearance settings](docs/aspecto.png)

The app is available in **English and Spanish**: the interface, word meanings, grammar notes and AI answers. It follows your Windows language the first time, and you can switch under "Appearance" ("Aspecto" in Spanish).

## Download

64-bit Windows 10/11: get the ZIP from [Releases](https://github.com/NestorManeiro/AsobiGO/releases), unzip it, copy your ROMs into `roms` and open `AsobiGO.exe`. There is nothing to install. Windows may warn that it doesn't recognize the app, because it isn't signed.

## Legal notice

- AsobiGO **does not include or distribute ROMs**, and does not link to places to get them.
- Use only your own backup copies of games you legally own. Each user is responsible for how they obtain their ROMs and for complying with the laws of their country; the author accepts no responsibility for it.
- AsobiGO is not affiliated with or endorsed by Nintendo or the rights holders of any game.
- It is provided as is, without warranty, under the terms of the [license](LICENSE).

## AI (optional)

Everything else works without AI. AsobiGO doesn't include one: if you want it to explain sentences and answer questions, bring your own.

- **Local and free**: install [Ollama](https://ollama.com) and download a model. The default is `gemma4:12b`, which takes about 8 GB and runs best with 12 GB of video memory:

  ```powershell
  winget install Ollama.Ollama
  ollama pull gemma4:12b
  ```

- **Something else**: under "AI settings" you can set another model, an OpenAI-compatible server (LM Studio, OpenRouter…) or Anthropic, with your own key. With an online AI, the game's sentences, your questions and the screenshots you ask about are sent to that service.
- **By voice**: the microphone in "Ask" uses Whisper on your PC. The app offers to download it (190 MB) the first time, and your voice never leaves the computer.

## Features

- **Reads the game, not the screen.** The first time you play a title, it learns the game's letters on its own while the first dialogues appear.
- **Study panel** with furigana, meanings, JLPT level, grammar, vocabulary and sentence history.
- **English or Spanish**, switchable at any time without losing your vocabulary.
- **Optional romaji** for beginners, in the sentence, vocabulary and history tabs.
- **Optional AI** to explain sentences and answer questions, typed or spoken. It can look at the game screen when you ask "what does it say here?". You bring your own, local or online.
- **Comfortable emulator**: resume where you left off, x2 speed, Xbox controller, configurable controls, full screen, themes and filters.

## How it reads the text

1. The modified mGBA core records which parts of the ROM are read, and by which instruction.
2. `FontFinder` locates the game's font from those reads.
3. `FontReader` recognizes each letter just once, by comparing its drawing with system fonts and using the usual order of character tables (あいうえお…). The result is saved.
4. From then on, each read of a letter is a character, and `PhraseTracker` builds the sentences.
5. `Proofreader` settles doubtful kanji from context, using the morphological dictionary.

## Limitations

- Tested with eight Japanese games, in stretches of about 15 minutes. Others may not work.
- An occasional kanji may be misread.
- It can't read text that the game draws as an image, such as titles and some menus.
- Windows only, and Japanese only. In Spanish, words without a Spanish translation in the dictionary show their English meaning.

## Building

You need the .NET 9 SDK. The prebuilt core is in `app/AsobiGO.App/native`.

```sh
cd app/AsobiGO.App
dotnet build -c Release
```

This puts the app in `compilado/AsobiGO`, with a ZIP next to it. Interface texts are in Spanish in the code, and [`data/en.json`](app/AsobiGO.App/data/en.json) holds their English translation. To rebuild the core, use [`app/compilar-nucleo.sh`](app/compilar-nucleo.sh) with MSYS2.

| Folder | Contents |
| --- | --- |
| `app/AsobiGO.App` | The app (C#, Avalonia) |
| `mgba` | Modified mGBA, without its test ROMs. [Changes from the original](docs/nucleo.md) (in Spanish) |

## License

AsobiGO's code and mGBA's are under the [Mozilla Public License 2.0](LICENSE). The dictionaries, JLPT lists and libraries have their own licenses: JMdict and KANJIDIC2 belong to the [EDRDG](https://www.edrdg.org/edrdg/licence.html) (CC BY-SA 4.0). Full details are in [LICENCIAS.txt](app/AsobiGO.App/publicar/LICENCIAS.txt).

Cover art that can be downloaded from the app comes from [libretro-thumbnails](https://github.com/libretro-thumbnails) and belongs to its respective owners.

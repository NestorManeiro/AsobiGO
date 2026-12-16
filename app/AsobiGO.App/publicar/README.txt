AsobiGO: learn Japanese by playing GBA games
============================================
(Español: LEEME.txt)

Getting started
  1. Unzip the folder anywhere you like (not inside Program Files).
  2. Copy your .gba ROMs into the roms folder.
  3. Open AsobiGO.exe. The first launch takes a little longer because it prepares the dictionary.

Windows may warn that it doesn't recognize the app, because it isn't signed:
"More info", then "Run anyway".

Language
The app, the word meanings and the AI can be in English or Spanish. The first time, it follows Windows.
Change it under "Appearance" ("Aspecto" in Spanish). Your vocabulary and saves stay the same.

Legal notice
AsobiGO does not include or distribute ROMs. Use only your own backup copies of games you legally own:
each user is responsible for how they obtain them, and the author accepts no responsibility for it.
AsobiGO is not affiliated with Nintendo or the rights holders of any game. It is provided as is, without warranty.

Text extraction
The first time you play a title, the app learns its letters on its own: play until a few dialogues have
come up, and it will tell you when it can read the game (usually under a minute of dialogue). What it learns
is kept in datos\letras. If a game is misread, go to "Customize" and choose "Learn them again". An occasional
kanji may be wrong, and text that the game draws as an image (titles, some menus) can't be read.

Controls
Z=A, X=B, A=L, S=R, Enter=Start, Backspace=Select, arrow keys, Space=x2 speed, P=pause,
Tab=study panel, F2=explain sentence, F3=ask by voice, F11=full screen, F5/F7=save/load state. An Xbox controller works
as soon as you plug it in: Y=x2, X=pause, left trigger=study, right trigger=explain sentence, right stick click=ask by voice.
Change any of them under "Controls", on the home screen. With the study panel closed, the top bar hides:
move the mouse to the top edge to see it.

Romaji
If you can't read kana yet, tick "Show romaji" under Sentence, Vocabulary or History.

What's in the folder
  AsobiGO.exe   the whole app
  roms          your games
  saves         saves, states and the point where you left off
  datos         the words and sentences you have seen, settings, images and the dictionary
  config.json   the AI in use
To update, replace only AsobiGO.exe. To make a backup, keep saves and datos.

AI (optional)
AsobiGO works without AI and doesn't include one: if you want it, install one on your PC or set up another.
It explains sentences and grammar, makes up examples and answers your questions under "Ask".
Choose it under "AI settings" or in config.json:

  Ollama, local and free (default). Install it and download the model:
    winget install Ollama.Ollama
    ollama pull gemma4:12b        (about 8 GB; best with 12 GB of video memory)
    "ia": { "proveedor": "ollama", "url": "http://localhost:11434", "modelo": "gemma4:12b", "clave": "" }

  Any OpenAI-compatible server (LM Studio, OpenRouter, OpenAI...):
    "ia": { "proveedor": "openai", "url": "http://localhost:1234/v1", "modelo": "model-name", "clave": "" }

  Anthropic (paid):
    "ia": { "proveedor": "anthropic", "url": "", "modelo": "claude-opus-5-5", "clave": "your-key" }

If you ask "what does it say here?" or press the camera, the AI also gets the game screen. The model must support
images (gemma4:12b does).

Microphone: the first time, the app offers to download Whisper (190 MB), which turns your voice into text on your PC,
without sending it anywhere. The game stops while you talk, and the question is sent when you stop talking.
If it fails to load, install:
  winget install Microsoft.VCRedist.2015+.x64

The key is stored unencrypted in config.json: don't share that file.
With an online AI, the game's sentences, your questions and the screenshots you ask about are sent to that service.

Licenses and credits: LICENCIAS.txt

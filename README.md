# AsobiGO

Aprende japonés jugando a juegos de GBA. Cargas tu ROM, juegas, y la app saca el texto exacto del juego según se pinta, sin OCR de pantalla: furigana, significado de cada palabra, nivel JLPT y vocabulario para repasar.

![Pantalla de aspecto de AsobiGO](docs/aspecto.png)

## Descargar

Windows 10/11 de 64 bits: baja el ZIP de [Releases](https://github.com/NestorManeiro/AsobiGO/releases), descomprímelo, copia tus ROMs a `roms` y abre `AsobiGO.exe`. No hace falta instalar nada. Windows puede avisar de que no conoce la app, porque no está firmada.

## Aviso legal

- AsobiGO **no incluye ni distribuye ROMs**, ni enlaza a sitios donde conseguirlas.
- Usa solo tus propias copias de seguridad de juegos que poseas legalmente. Cada usuario es responsable de cómo obtiene sus ROMs y de cumplir las leyes de su país; el autor no se hace responsable de ello.
- AsobiGO no está afiliado a Nintendo ni a los titulares de ningún juego, ni cuenta con su respaldo.
- Se ofrece tal cual, sin garantías, según la [licencia](LICENSE).

## IA (opcional)

Todo lo demás funciona sin IA. AsobiGO no incluye ninguna: si quieres que explique frases y responda preguntas, pon la tuya.

- **Local y gratis**: instala [Ollama](https://ollama.com) y descarga un modelo. El que viene configurado es `gemma3:12b`, que ocupa unos 8 GB y va mejor con 12 GB de memoria gráfica:

  ```powershell
  winget install Ollama.Ollama
  ollama pull gemma3:12b
  ```

- **Otra**: en «Ajustes de IA» puedes poner otro modelo, un servidor compatible con OpenAI (LM Studio, OpenRouter…) o Anthropic, con tu propia clave. Con una IA de internet, las frases del juego y tus preguntas se envían a ese servicio.

## Qué hace

- **Lee el juego, no la pantalla.** La primera vez que juegas a un título aprende sus letras sola, mientras salen los primeros diálogos.
- **Panel de estudio** con furigana, significado, nivel JLPT, gramática, vocabulario e historial de frases.
- **IA opcional** para explicar frases y responder preguntas. Pones tú la tuya, en local o por internet.
- **Emulador cómodo**: reanuda donde lo dejaste, velocidad x2, mando de Xbox, controles configurables, pantalla completa, temas y filtros.

La interfaz y las ayudas están en español.

## Cómo lee el texto

1. El núcleo de mGBA modificado registra qué zonas de la ROM se leen y desde qué instrucción.
2. `FontFinder` localiza la fuente del juego a partir de esas lecturas.
3. `FontReader` reconoce cada letra una sola vez, comparando su dibujo con fuentes del sistema y usando el orden habitual de las tablas (あいうえお…). El resultado se guarda.
4. Desde entonces, cada lectura de una letra es un carácter, y `PhraseTracker` forma las frases.
5. `Proofreader` decide los kanji dudosos según el contexto, con el diccionario morfológico.

## Limitaciones

- Probado con ocho juegos japoneses, en tramos de unos 15 minutos. Otros pueden no funcionar.
- Puede fallar algún kanji suelto.
- No lee el texto que el juego dibuja como imagen, como títulos y algunos menús.
- Solo Windows y solo japonés a español. Parte del diccionario no tiene traducción al español.

## Compilar

Necesitas el SDK de .NET 9. El núcleo ya compilado está en `app/AsobiGO.App/native`.

```sh
cd app/AsobiGO.App
dotnet build -c Release
```

Deja la app en `compilado/AsobiGO` y un ZIP al lado. Para recompilar el núcleo, usa [`app/compilar-nucleo.sh`](app/compilar-nucleo.sh) con MSYS2.

| Carpeta | Contenido |
| --- | --- |
| `app/AsobiGO.App` | La app (C#, Avalonia) |
| `mgba` | mGBA modificado, sin sus ROMs de prueba. [Cambios respecto al original](docs/nucleo.md) |

## Licencia

El código de AsobiGO y el de mGBA están bajo [Mozilla Public License 2.0](LICENSE). Los diccionarios, las listas JLPT y las bibliotecas tienen sus propias licencias: JMdict y KANJIDIC2 son del [EDRDG](https://www.edrdg.org/edrdg/licence.html) (CC BY-SA 4.0). El detalle completo está en [LICENCIAS.txt](app/AsobiGO.App/publicar/LICENCIAS.txt).

Las carátulas que se pueden descargar desde la app vienen de [libretro-thumbnails](https://github.com/libretro-thumbnails) y pertenecen a sus titulares.

# WoodFinish

A desktop app for planning a woodworking project from the CAD model to the page on your website.
Built with Godot 4.7 (.NET) in C#.

## What it does

The tabs follow the work from left to right.

| Tab | What you do there |
|---|---|
| **Project** | Name the project, write down what you are building and why, see where it stands. |
| **Model** | Import the CAD model, look at it in 3D, give every part a material, fix the grain direction, mark bought parts. Parts are drawn with a wood look that matches the material. |
| **Cut plan** | Lay the parts out on boards: your own stock first, then boards to buy. Drag pieces by hand where you know better. |
| **Tasks and lists** | Let Claude plan the steps, the shopping list and the tools list around the tools and materials you own. Tick steps off, write down how it went, attach photos. |
| **Website** | Let Claude write the page in English and German from the project and your notes, write it into your Hugo site, then commit and push. |
| **Workshop** | The tools, boards and supplies you already have, and the materials you buy (sizes, prices, look). |
| **Settings** | Claude sign-in and model, the website folder, where data is kept. |

## Run it

You need Godot 4.7.2 (.NET version) and the .NET 8 SDK. Git must be on the PATH for "Commit and push".

- Open `project.godot` in the Godot editor and press F5, or
- build and start it from a terminal:

  ```
  dotnet build WoodFinish.csproj
  <path to>\Godot_v4.7.2-stable_mono_win64.exe --path .
  ```

For a first try: **Project > New project**, then **Project > Import CAD model**, choose
`samples/bookshelf.obj` and answer "Millimetres".

## Getting a model from SolidCraft

The design file itself can be imported directly. Exports work too.

| Format | Notes |
|---|---|
| SolidCraft design (`.sc`) | Needs SolidCraft installed: its command-line tool rebuilds the design. Body names are kept. The file is only read. |
| 3MF | Keeps part names, units and colours. |
| STL, OBJ | No units, so the app asks. An STL has no part names either: it is split into its separate solids. |
| glTF / GLB | Part names are kept. Units are metres. |
| STEP | Needs FreeCAD installed (free, freecad.org). Set the path under Settings if it is not found. |

Every part is measured from its shape: the longest side is taken as the length and the grain runs along it.
Where that is wrong, select the part on the Model tab and use "Turn grain 90°" or "Use next face".

## Claude

Claude is used for two things: the build plan (steps, shopping list, tools) and the web page.

Ways to sign in, any one of them:

1. Run `ant auth login` once in a terminal. No key to create or store.
2. Paste an API key under **Settings**. It is encrypted for your Windows account (DPAPI) and kept in
   `%APPDATA%\WoodFinish\settings.json`.
3. Set the `ANTHROPIC_API_KEY` environment variable.

The key is never written into this repository or into a project folder.

What is sent: part names, sizes and materials, your goals and notes, and your tool, stock and supply lists.
For the web page also the task notes and, unless you turn it off under Settings, up to 20 of the photos you
marked for the website, scaled down to 1024 pixels.

The model is `claude-opus-5-5` unless you choose another one under Settings. For models that support it, a
request that the safety system declines is automatically answered by a fallback model.

## Website

Set the folder of your Hugo site under **Settings**. The app then:

- writes `content/<section>/<slug>.md` and `<slug>.de.md`, and the pictures into `static/images/<slug>/`;
- commits exactly those files when you press "Commit and push", and asks first, listing them;
- leaves every other change in that folder alone, staged or not.

Nothing is online until you press "Commit and push". Check the page first with `hugo server`.

## Where your data is kept

| What | Where |
|---|---|
| Settings and the encrypted key | `%APPDATA%\WoodFinish\settings.json` |
| Projects | `Documents\WoodFinish\projects\<name>\` (`project.json`, `parts/`, `model/`, `photos/`, `web/`) |
| Tools, stock, supplies | `Documents\WoodFinish\inventory.json` |
| Materials | `Documents\WoodFinish\materials.json` |

The data folder can be changed under Settings. Setting the environment variable `WOODFINISH_HOME` to a
folder keeps settings and data there instead, which is handy for trying things out.

## Working on the code

`docs/ARCHITECTURE.md` describes the modules and the conventions.

A quick check that everything still starts and draws, without touching your real data:

```
set WOODFINISH_HOME=C:\some\scratch\folder
<godot console exe> --path . -- --tour samples\bookshelf.obj C:\some\scratch\folder\shots
```

It imports the sample, assigns materials, plans the boards, saves a screenshot of every tab and quits.

## Not verified yet

- Requests to Claude have not been run against the live API.
- STEP import has not been run (FreeCAD was not installed on the development machine).
- Editing in the tables, the dialogs and dragging pieces on the cut plan have only been compiled, not exercised.

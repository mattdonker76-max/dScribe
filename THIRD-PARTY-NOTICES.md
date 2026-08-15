# Third-party notices

dScribe ships with the following third-party material. Each entry names what is
included, who holds the copyright, and under what licence it is redistributed.

Package dependencies are listed separately in the project files; this document
covers material that is **bundled into the application** and therefore travels
to the user's machine.

---

## Fonts

> **Not currently shipped in the application.** Both families were used in the
> interface for a day and reverted — the system font reads better for
> transcripts, which is what the app is for. The files live in `brand/fonts/`
> at the repository root, deliberately outside the app's `Assets` folder, since
> the Windows App SDK globs that folder into every package. They are kept for
> the HTML reports, which embed them subset and base64-encoded so a digest
> opened offline still carries the branding. The notices below therefore apply
> to the exported reports, not to the installed application.

Both font families are used under the **SIL Open Font License, Version 1.1**.
The OFL permits bundling, redistribution and sale with software. What it asks in
return is that the copyright notice and the licence travel with the font, that
the fonts are not sold on their own, and that any modified version is not
distributed under the original reserved font name. dScribe ships them unmodified.

The full licence text for each family sits beside the font files in
`src/RadioTranscriber.App/Assets/Fonts/`.

### Tektur

- Copyright 2023 The Tektur Project Authors — <https://github.com/hyvyys/Tektur>
- Licence: SIL Open Font License 1.1 — `Assets/Fonts/OFL-Tektur.txt`
- Bundled face: `Tektur-Regular.ttf` (weight 400)
- Used for: headings, navigation, buttons and small uppercase labels

### Outfit

- Copyright 2021 The Outfit Project Authors — <https://github.com/Outfitio/Outfit-Fonts>
- Licence: SIL Open Font License 1.1 — `Assets/Fonts/OFL-Outfit.txt`
- Bundled faces: `Outfit-Regular.ttf` (weight 400), `Outfit-Bold.ttf` (weight 700)
- Used for: body text throughout the interface

Only these three static instances are shipped. The variable versions of both
families are deliberately excluded: WinUI renders a single instance regardless,
so they would add weight without adding anything.

The same two families are embedded, subset to Latin, in the HTML reports the app
exports, so a digest opened offline or years later still carries the branding.

---

## Runtime and libraries

| Component | Licence |
|---|---|
| Whisper.net and its runtimes | MIT |
| NAudio | MIT |
| Microsoft.Data.Sqlite | MIT |
| ExcelDataReader | MIT |
| Windows App SDK | MIT |

Deliberately **not** used: ffmpeg, and any library carrying a GPL or LGPL
obligation. Audio decoding uses NAudio for exactly this reason.

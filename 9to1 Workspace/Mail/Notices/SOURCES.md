# Connect dependencies

The Mail project uses pinned NuGet packages. Its unmodified MailKit and HtmlSanitizer sources are Git submodules. MailKit already includes the exact MimeKit source as a nested submodule. Initialise from the repository root with `git submodule update --init --recursive -- "9to1 Workspace/Mail/Source/MailKit" "9to1 Workspace/Mail/Source/HtmlSanitizer"`. Use the standard guarded Desktop build. Keep matching source commits, packages and notices together on update. No separate installation is needed to use the packaged app.

| Component | Package version | Source and terms |
| --- | --- | --- |
| MailKit | 4.18.0 | [MIT notice](https://github.com/jstedfast/MailKit/blob/9d3859a7855e3e17582c07fd01972b8e262bf176/LICENSE) |
| MimeKit | 4.18.0 | [MIT notice](https://github.com/jstedfast/MimeKit/blob/77f522c2095eca3173998f9076dd7c5258bcd5a4/LICENSE) |
| HtmlSanitizer | 9.2.1039 | [MIT notice](https://github.com/mganss/HtmlSanitizer/blob/0417018d81765e3e15126a65f5a49d71e55f0920/LICENSE.md) |
| AngleSharp | 1.7.2 | [MIT notice](https://github.com/AngleSharp/AngleSharp/blob/3718d6804dd3a3781efcd1ccd7bdcb10a4352edd/LICENSE) |
| AngleSharp.Css | 1.0.2 | [MIT notice](https://github.com/AngleSharp/AngleSharp.Css/blob/d158478f58882dad1d595dc7bb2286f3da4bf6ea/LICENSE) |
| bc-csharp | 2.7.0 | [MIT notice](https://github.com/bcgit/bc-csharp/blob/4007498b13582d90ee1eda5d9920c324428b98b3/LICENSE.md) |

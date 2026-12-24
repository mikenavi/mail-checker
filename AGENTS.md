# Mail Checker

Reply concisely in Russian unless the user requests another language. Write documentation and release notes in English.

- From the repository root, check `git status -sb` and preserve existing work. See [Development](docs/DEVELOPMENT.md) for focused checks, isolated smoke tests and releases.
- Use the .NET 10 SDK and Node.js 22+ via mise. For a fresh checkout, run `mise exec -- npm --prefix src/MailChecker.Web ci`, then `mise exec -- npm --prefix src/MailChecker.Web run build` and `dotnet build MailChecker.sln -c Release`.
- Put shared behavior in `src/MailChecker.Core`. Windows (`MailChecker.App`), Linux (`MailChecker.Linux`) and macOS (`MailChecker.Mac`) own native windows, tray menus and OS services.
- For settings changes, trace `src/MailChecker.Web/src/lib/{bridge,types}.ts` through `src/MailChecker.Core/WebView/WebViewBridge.cs` to all hosts. Keep EN/RU strings in sync across React and C#.
- Build the web UI before rebuilding any host. All hosts embed `dist` at compile time and can compile with missing or stale assets.
- Write release notes strictly as a concise English changelog of what changed in that release (`Added`, `Changed`, `Fixed`, plus short release-specific `Notes` only when needed, such as experimental or verification caveats). Do not paste installation manuals, full asset lists, or README boilerplate into release notes; link to docs instead. Keep `CHANGELOG.md` as the source of truth and generate GitHub release notes from it.
- Run `dotnet test tests/MailChecker.Tests -c Release` for shared logic. Use synthetic data. Keep passwords in the OS credential store and out of settings, logs and UI responses.
- Treat ignored `ACCOUNTS.md`, `reference/` and runtime data as private. An unisolated `--exit` can stop the user's running app.

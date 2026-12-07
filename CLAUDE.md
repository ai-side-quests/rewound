# Rewound: notes for Claude Code

- **Start by reading `SPEC.md` and `NOTES.md`.** Build in the milestone order of SPEC §15. Finish and test each milestone before starting the next.
- **Stack: C# / .NET 10** (see SPEC §2). Solution: `Rewound.slnx`. Build and test with `dotnet build` / `dotnet test` from the repo root.
- `reference/` is the working prototype: a C# report generator plus `iphone_music.py`, which really ran against a real phone and iTunes. Reuse its logic (the C# can be adapted directly); don't copy its structure, and don't build the reference project itself.
- iPhone access is our own read-only client in `src/Rewound.Device` (usbmux → lockdown → AFC). Keep it read-only: **never add a write, delete, rename or pairing operation. Never write to the phone.**
- Development and testing happen on the owner's Windows PC with a real iPhone and iTunes. Anything that writes to iTunes needs a **dry run first**, and the owner confirms before any `--apply`/Apply.
- The owner's real prototype data (snapshots, phone pulls, reports) is in a `MyWrapped` folder under Documents; `CLAUDE.local.md` (untracked) has the path and other private context. Read that data for migration; never modify or delete it. Put test pulls in a temp folder, not the repo.
- Keep personal details (names, paths, song titles, play counts, device IDs) out of tracked files; they go in `CLAUDE.local.md`.
- Repo: `ai-side-quests/rewound` (public, MIT). Git identity is set locally for this repo; don't change it or set it globally. Never commit data files (see `.gitignore` and SPEC §13).
- Keep the app lightweight: WPF + WebView2, few dependencies, no heavy UI component suites.
- Use US English everywhere (spelling, dates as MM/DD/YYYY in UI text).

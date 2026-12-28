# Contributing to Drako Monitor

## Release checklist

1. Review the complete change set. Update the version, English repository description, README, user guide, bundled instructions and release notes for the actual build. Include requirements, permissions and known limitations.
2. Build in a clean staging directory with no screenshots folder. Run the built executable with `--demo --screenshots --lang=en` and wait for exit. Use only synthetic data, including simulated stress results. Never connect to a host for screenshots.
3. Replace every tab preview, including unchanged tabs. Check the count and order against navigation. Inspect every PNG for legibility, complete cards, English labels and private information. Update the gallery links when tabs change.
4. Commit and push the reviewed source, documentation and screenshots. Verify the remote commit. Build and package from that revision, scan Windows artifacts and verify checksums. Keep source and binaries tied to their original tag.
5. Build the distributed executable with `./build.ps1 -Release <new folder>` from the committed revision, with the Google sign-in values in the environment or `DRAKO_ROOT` set to the Drako sources. The folder gets exactly four files: `DrakoMonitor.exe`, its release manifest, `index.json` and `latest.json`. Nothing is uploaded. These files must be in the Drako update storage before the version reaches users, otherwise other Drako apps cannot verify it. Never rebuild after this step: the files describe the exact bytes.
6. Publish English notes with links to the guide and gallery. Only promote an approved stable release. Verify GitHub Latest, the direct Windows download, archive contents, checksums, repository description and all gallery images after publishing. Keep previews separate from Latest.

Keep all public documentation, release notes and screenshot labels in English. Use the demo mode for public screenshots. Never commit local connection profiles, logs, credentials, history or live captures.

## Readable text

- Use Inter at 15–16 logical pixels for body text, controls and fields. Keep captions, chart labels and table text at 14 or larger.
- Use 16–18 for card titles, 18–24 for section titles and larger type for key values. Use semibold for emphasis.
- Align icons and their labels vertically. Allow wrapping or additional space for longer translations. Keep important values and actions fully visible.
- Check narrow windows, increased Windows scaling and longer translations before release. Never shrink text to make a row fit.
- Keep strings in the embedded language table. Use the English text as the lookup key. Keep the technical identifiers and units accurate.

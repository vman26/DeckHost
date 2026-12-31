# Public launch checklist

DeckHost's repository is public, with everything in one repository under GPL-3.0. What's left by hand
before announcing it:

## Repository settings

- [ ] **Settings → Actions → General → Fork pull request workflows:** *Require approval for
      first-time contributors*.
- [ ] **Settings → Code security:** turn on *Private vulnerability reporting* (SECURITY.md links to
      it), *Dependabot alerts* and *Secret scanning*.
- [ ] **Settings → Rules:** a ruleset for `main` requiring a pull request and the **build** workflow.
- [ ] **Settings → Pages → Source: GitHub Actions**, then run the **docs** workflow (or push to `main`).
      The docs appear at `https://vman26.github.io/DeckHost/`, which is where the app's Help links.
- [ ] **Settings → General → Features:** Issues on; Discussions on if you want a place for questions
      that aren't bugs.
- [x] **Sponsor button:** `.github/FUNDING.yml` (GitHub Sponsors and Buy me a coffee).
- [x] **The plugin catalog:** `vman26/deckhost-plugins` ([guide](plugin-store.md)).
- [ ] Look at the repository logged out (or in a private window) and read the README as a stranger.

## Release and announce

- [ ] **First release:** tag `v0.1.0` (or whatever you want the first public version to be) on `main`.
      The release workflow builds Windows, Linux and macOS, checks each, and publishes them with
      checksums, build provenance and the OBS plugin package.
- [ ] **Windows signing:** [SignPath Foundation](https://signpath.org) (free for open-source
      projects) couldn't give DeckHost a certificate for now. Apply again later; they need the public
      repository, a release built by GitHub Actions and a description of the project. Once approved
      they give you an organization, project and signing policy, and the release workflow gets a
      SignPath signing step (ask for it; it takes their values). Until then releases are unsigned,
      with checksums and build provenance, and the docs and release notes tell users what to do
      (Windows: *More info → Run anyway*). See [Code signing](releasing.md#code-signing).
- [ ] **VirusTotal:** add the `VT_API_KEY` secret (a free VirusTotal account's API key), so every
      release is scanned and false positives show up before users hit them
      ([False positives](releasing.md#false-positives)).
- [ ] **macOS:** with the Apple Developer Program (99 USD/year) the existing `MACOS_*` secrets sign
      and notarize; without it, users right-click → Open the first time.
- [ ] **Fill in the OBS entry** in the plugin catalog with the release's package and checksum.
- [ ] **Announce** small: one post in one place, asking for a few testers. Not a launch.
      - Read the community's own rules on the day you post, also about AI-made projects. When they don't
        say, ask a moderator first.
      - Say in the first lines that DeckHost is written by AI and which deck it was tested on.
      - Not in r/opensource: since October 2026 it doesn't allow projects made with AI.
      - Not in the communities of other deck apps, such as OpenDeck.
      - Hacker News doesn't want generated text, so a post there has to be your own words.

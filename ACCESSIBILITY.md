# Accessibility

Shuka helps people discover, download, and read translated web novels. We want the app to be usable by people with diverse vision, hearing, motor, cognitive, and assistive-technology needs, and we want contributors to consider accessibility when making changes.

This statement describes our accessibility goals, contributor expectations, and how to report barriers. It does not claim that the project meets a particular WCAG level. No formal accessibility conformance evaluation has been completed.

## Priorities

Our current priorities are:

- Making important information and controls understandable without relying only on color or visual appearance.
- Supporting keyboard navigation and input in the Windows experience.
- Supporting screen readers, touch interaction, text scaling, and system accessibility settings in the Android app where the platform and frameworks allow it.
- Making status and errors available as text rather than relying only on animations, progress visuals, or color.
- Preserving usable layouts when people enlarge text or change display settings.
- Making EPUB output as readable and navigable as practical in external e-reader applications.

We aim to improve these areas over time, but support can vary by platform, device, screen reader, browser, terminal, and e-reader. “Best effort” does not mean every combination has been tested.

## Contributor expectations

Accessibility should be considered for changes that affect the user interface or user experience. In particular:

- Do not communicate meaning with color alone. Pair visual indicators with text or another accessible cue where practical.
- Give icons-only controls clear labels and, where supported by the platform, accessibility descriptions.
- Ensure controls can be reached and operated using the input methods expected on their platform.
- Keep important messages and errors understandable as text, including when animations or visual indicators fail.
- Avoid introducing content that depends on users hearing audio, seeing color, or using precise pointer movements.
- Test layout and interaction with larger text and narrow screens where practical.
- Run `dotnet test Shuka.Test/Shuka.Test.csproj -c Release` for changes covered by the test project.

The current CI workflow builds the Windows and Core projects and runs the Core test suite. It does **not** currently perform automated screen-reader, keyboard, color-contrast, or Android UI accessibility checks. Contributors should therefore describe any manual accessibility checks they performed in the pull request.

For user-facing accessibility changes, include:

- What was changed and which user need it addresses.
- The platform or screen tested, if applicable.
- The assistive technology, input method, display setting, or screen size used.
- Any remaining limitations or scenarios that were not tested.

## Reporting accessibility issues

Please report barriers in the normal [GitHub issue tracker](https://github.com/seizue/Shuka/issues/new/choose). You do not need to disclose a disability or use a particular issue template.

When reporting a problem, include as much of the following as you are comfortable sharing:

- What you were trying to do.
- What happened instead.
- The affected screen, command, or workflow.
- Platform: Windows CLI, Windows TUI, Android app, or generated EPUB.
- App or CLI version.
- Device model and Android version, when relevant.
- Windows version and terminal application, when relevant.
- Browser or e-reader application, when relevant to EPUB output.
- Screen reader, keyboard, switch, voice-control, magnification, or other assistive technology in use.
- Relevant screenshots, recordings, or logs.

Screenshots and recordings are optional. Avoid including API keys, personal book content, or other sensitive information.

### Severity

Issue reports are welcome at every level. Maintainers may assign or confirm severity during triage; reporters do not need to choose one.

- **Blocker:** A user cannot complete an essential task, such as starting a download or recovering from an error, even with available workarounds.
- **Major:** A user can complete a task only through a difficult or unreliable workaround, or important information is unavailable to them.
- **Moderate:** A task can be completed, but it is unnecessarily difficult, confusing, or requires extra effort.
- **Minor:** A small usability or presentation issue that does not substantially prevent task completion.

These labels describe impact; they are not legal or standards classifications.

### How we respond

We aim to acknowledge accessibility reports within a few days. Response time depends on maintainer availability, and complex reports may take longer.

When possible, we will:

- Confirm whether the report describes an accessibility barrier.
- Explain any immediate workaround.
- Track the issue and provide updates when its status changes materially.
- Ask for additional information only when needed.
- Invite the reporter to verify a fix when practical.

We cannot promise a fixed release date for every issue. Workarounds and partial fixes may be provided while a complete solution is developed.

## Ownership and maintenance

The project maintainers are responsible for accessibility. They review accessibility-related pull requests, triage reports, keep this statement current, and decide when a reported limitation needs documentation or a code change.

There is no fixed accessibility review cadence. This statement should be reviewed when accessibility behavior changes materially, when new platforms or major UI areas are added, or when an accessibility issue reveals that the statement is inaccurate.

If responsibility for accessibility changes, the handoff should be recorded in the project’s contributor or maintainer documentation.

## Supported environments

### Windows CLI and TUI

- Windows desktop installations produced by the project.
- Command-line and interactive terminal use.
- Compatibility with common Windows terminals should be evaluated rather than assumed.
- Keyboard navigation and screen-reader behavior have not yet been formally verified.

### Android

- The Android app is built for `net10.0-android` and distributed as an APK.
- Touch input, Android text-size settings, system themes where implemented by the app, and common screen sizes are areas to evaluate.
- Screen-reader compatibility, including TalkBack, has not yet been formally verified.

### Generated EPUBs

- EPUB files are intended for use with e-reader applications.
- Accessibility of the final reading experience depends on the reader application, operating system, user settings, and the structure generated by Shuka.
- Shuka does not currently provide a comprehensive EPUB accessibility validation process.

## Known limitations

No formal accessibility audit has been completed, so this section does not claim that the environments listed above are free of barriers.

Current areas that need evaluation include:

- Whether all Android controls expose useful names and actions to Android screen readers.
- Whether every gesture-operated control has an equivalent accessible operation.
- Whether the Windows TUI is usable with screen readers and alternate keyboard workflows.
- Whether generated EPUBs consistently provide useful document structure and navigation.
- Whether text, status indicators, and progress information remain understandable with enlarged text or high-contrast settings.
- Whether all themes maintain readable contrast in every state, including disabled, selected, warning, and error states.

If you encounter one of these or another barrier, please report it. Tracked issues may be added here as they are identified.

## Feedback and improvements

Users and contributors can suggest improvements to this statement by opening a normal issue or pull request. Please explain the barrier you experienced, the environment where it occurred, and any suggestion you have for improvement.

Suggestions about this document are welcome even if they do not include a detailed technical report. Active barriers should be reported through the issue process above so they can be tracked and prioritized.

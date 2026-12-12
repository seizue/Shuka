# Security Policy

## Supported versions

Only the latest release is supported with security fixes. Older releases may contain known issues — please upgrade before reporting problems.

| Version | Supported |
|---------|-----------|
| Latest release | Yes |
| Older releases | No |

## Reporting a vulnerability

**Please do not open a public GitHub issue for security vulnerabilities.**

Instead, report privately via [GitHub Private Vulnerability Reporting](https://github.com/seizue/Shuka/security/advisories/new) (Security → Advisories → "Report a vulnerability").

Include:

- A description of the vulnerability and its potential impact
- Steps to reproduce or a proof of concept
- The affected platform (Windows app / Android app / CLI) and version
- Any suggested fix, if you have one

You can expect an acknowledgment within a few days. I'll keep you updated on progress and coordinate disclosure timing with you.

## Scope

**In scope:**

- Vulnerabilities in Shuka's own code (`Shuka.Core`, `Shuka.Windows`, `Shuka.Android`)
- Issues with BYOK API key handling or storage
- Path traversal, injection, or unsafe file handling in download/EPUB generation
- Insecure update or installer behavior

**Out of scope:**

- Vulnerabilities in the third-party novel sites Shuka scrapes — report those to the sites themselves
- Rate limiting or access controls on translation providers (Shuka intentionally uses free public endpoints with pacing)
- Issues requiring the user to install malware or grant unusual permissions first
- Social engineering or physical access attacks

## Security notes for users

- **BYOK keys** are stored locally on your device and sent only to the translation provider you configure. They are not transmitted to any Shuka server (there is none).
- Shuka downloads content from third-party sites you specify — review the source URLs you use.
- Downloaded EPUBs and checkpoints are written to your local filesystem; keep your download directory private if it contains copyrighted material.
- The Windows installer requests the permissions it needs at install time; the Android app requests network access for downloads and translation.

## Acknowledgments

If you report a valid vulnerability that gets fixed, I'll credit you here (with your permission) once a fix ships.

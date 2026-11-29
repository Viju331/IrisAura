# Security Policy

## Reporting a vulnerability

Please **do not** open a public issue for security problems.

Use GitHub's private vulnerability reporting:
**Security → Report a vulnerability** on https://github.com/Viju331/IrisAura.

Include the affected component, Windows build, steps to reproduce and impact. A support file
(IrisAura Island → *Settings… → Create a support file…*) helps; look inside before you attach it.

## How we respond

| Step | Target |
|---|---|
| Acknowledge the report | 7 days |
| Confirm or reject, with a severity (critical / high / medium / low) | 14 days |
| Fix released for critical or high | 30 days (sooner when it is being exploited) |
| Fix released for medium or low | next planned release |
| Public advisory (GitHub Security Advisory) and credit, if wanted | with the fix |

While a fix is pending we may publish a workaround, such as switching off an Island activity source in
*Settings…*, blocking an SDK app, or rolling back to the previous MSI. Severity follows impact: anything that runs
code as another user, reads another user's data, or makes the Island accept activities from an app the user did not
allow is high or critical.

## Scope notes

- **IrisAura Face Lab** is a research tool. Its face matching is not an authentication factor, and
  reports that RGB face matching can be spoofed are expected; they are still welcome when they show
  a gap in our documented limits.
- **Custom Windows sign-in** was stopped after the Phase 0B feasibility gate (ADR 0011); no IrisAura component is
  registered with Windows sign-in. Any issue that could lock a user out of Windows or bypass Windows sign-in is
  treated as critical.
- Please never send real face images, embeddings, passwords or other personal data in a report.

## Supported versions

| Component | Version | Supported |
|---|---|---|
| IrisAura Island | latest published release | ✅ security fixes |
| IrisAura Island | older releases | ❌ upgrade first |
| IrisAura Face Lab | research builds | ⚠ best effort; never an authentication factor |

No production-signed release has been published yet (development-signed builds only; KNOWN_ISSUES KI-039).

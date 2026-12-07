# Security policy

Obliterator exists to remove data for good, so a bug that leaves data recoverable while the app
reports success is treated as a security issue.

## Reporting a vulnerability

Please report security problems privately through GitHub: open the repository's **Security** tab
and choose **Report a vulnerability**. Don't open a public issue for them.

Useful details:

- Obliterator version (Preferences › About) and operating system
- File system and drive type (HDD, SSD, USB flash, network share)
- What you shredded, what you expected and what you could still recover, and with which tool

You can expect a first reply within a week. Fixes are released as a new version, and the
advisory is published once the fix is available.

## Supported versions

Only the latest release receives fixes.

## Known limits (not vulnerabilities)

These are inherent to overwriting files in place, are documented in the app and the README, and
are not treated as bugs:

- SSDs, NVMe and flash drives may keep old copies in cells the operating system can't address
  (wear levelling, over-provisioning).
- Copy-on-write file systems (Btrfs, ZFS, ReFS), snapshots, System Restore points, backups and
  cloud-sync version history can keep copies outside the file being shredded.
- File-system journals may still record old file names.

# 019 Close the tag window before gh release create

As the owner of RoomKit, I want the release tag to be checked right before it is used, so that a tag can never point at another commit than the attested package.

Category: security
Severity: low

## What

In .github/workflows/release.yml, either check the remote tag right before `gh release create` and fail when it exists on a commit other than $RELEASE_TARGET, or create the tag on $RELEASE_TARGET first and pass `--verify-tag`. Keep the early check in the version job. Add tests for a tag that appears after the version job, on the release commit and on another one.

## Why

The existing-tag check runs in the version job, before the tests. A tag vX.Y.Z-develop.N pushed while they run (needs write access) makes `gh release create` ignore `--target`, so the tag could point at another commit than the attested one.

## Notes

From job 510 (RoomKit#17), round 2: review-security 1. The user approved this item.

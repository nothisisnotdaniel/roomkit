# 017 Prereleases on every develop commit

As the user, I want a prerelease of RoomKit for every commit on develop, so that I can try what is on develop before it is released.

Category: ci

## What

A workflow on push to develop runs the tests and, when they pass, publishes a GitHub prerelease `vX.Y.Z-develop.N`, with the version rule, signing and cleanup of old prereleases the other projects use. The release from main stays, and installed copies on the release channel never update to a prerelease.

## Why

RoomKit builds only from main today.

## Notes

One identical workflow for both factories and every project, planned on 2026-11-29 for the week of 1 December.

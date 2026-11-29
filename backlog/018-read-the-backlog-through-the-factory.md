# 018 Read the backlog through the factory's job.py

As the user, I want the app to read backlogs through job.py, so that it shows them wherever they are kept.

Category: feature

## What

Replace the direct reading of backlog.md and story files, including the edit and live-update paths, with job.py's JSON read command, and write through job.py as well. Poll no faster than its cache. Show a failed read as a failure, never as an empty backlog. The shared parts live here; ControlRoom and PlayRoom follow.

## Why

The backlog can then move out of the repository without the app losing sight of it.

## Notes

One identical workflow for both factories and every project, planned on 2026-11-29 for the week of 1 December.

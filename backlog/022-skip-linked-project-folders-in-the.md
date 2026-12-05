# 022 Skip linked project folders in the week resolver

As the room maintainer, I want the week resolver to ignore project folders reached through a link, so that a link cannot pull files from outside the factory root into the weekly plan.

Category: security
Severity: low

## What

In src/RoomKit/WeekResolver.cs, IsProject decides a folder is a project with File.Exists on its CLAUDE.md, which follows links. Treat a project folder (or its CLAUDE.md) that is a symbolic link or reparse point as no project. job.py week uses os.path.isfile, which follows links too, so change job.py the same way in a factory job and update the shared WeekCases so both stay in step.

## Why

Job 554 left this as a low-severity security nit (review-security 2): a linked folder outside the root would be read as a project. Fixing only RoomKit would make it disagree with job.py week and break the parity cases, so it needs its own job.

## Notes

Proposed by job 554-weekly-plan-resolver.410d47113706488c9dd87adcea36b668 (round 1, review-security 2).

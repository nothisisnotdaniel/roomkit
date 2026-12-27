# 002 Job records are not read through a linked factory folder

Status: accepted
From: RoomKit #57, 2026-12-27

## Context

Estimates checked only the last part of the jobs path, and the week page checked neither part, so a linked factory folder was followed when job records were read.

## Decision

When estimates or the week page read job records, a link at factory or at factory/jobs under the root is refused: those jobs are not counted and no error is shown. The root itself and the records clone may be links, because the user chooses those paths.

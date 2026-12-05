# 023 Cancellation token for the week plan reader

As a host app, I want WeekPlanReader.Answer to take a CancellationToken, so that a cancelled push stops reading the plan and job files.

Category: security
Severity: low

## What

Add an optional CancellationToken to WeekPlanReader.Answer and pass it to every file read it does.

## Why

PlayRoom job 558 security nit: WeekBadge uses WaitAsync, so a cancelled push leaves the reads running in the background.

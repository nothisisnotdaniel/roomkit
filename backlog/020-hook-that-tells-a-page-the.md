# 020 Hook that tells a page the backlog or weekly plan changed

Category: feature

## What

Add a roomKitHooks event, fired from live.js on every live check whatever view is shown, that carries whether the backlog fingerprint (and, once the server reports it, the weekly plan) changed since the last check. Apps subscribe with roomKitHooks.on and refetch their own page. Document the event and its payload next to the existing hooks.

## Why

ControlRoom #192 (This week page) could not refresh live: liveChecked runs only while the board or a job page is shown and carries no backlog flag, so the page reloads only when opened or when the week changes.

## Notes

From job 551-this-week-page (ControlRoom #192), whose spec moved live refresh out of scope. A ControlRoom follow-up then adds live refresh to the This week page.

# 001 RoomKit does not watch its config files

Status: accepted
From: RoomKit #42, 2026-12-25

## Context

WebApplication.CreateBuilder adds config files with reloadOnChange true, which starts a file watcher; on macOS that calls FSEventStreamStart, which hangs when fseventsd is overloaded (seen in job 873). Nothing in RoomKit uses config reload.

## Decision

RoomKitApp.Create builds the app with config reload off; RoomKit reads its configuration once at startup.

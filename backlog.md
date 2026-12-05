# RoomKit backlog

`/factory next --project RoomKit` runs the first open item, checks it off and records the job id.
Each item is a user story in its own file under `backlog/`, numbered `NNN-slug.md`; the line links it as `#N`.
The order of the lines is the priority. Add items with `python3 factory/tools/job.py add --project RoomKit '<json>'`
(or by hand: write the story file first, then the line), and keep a number once it is given.
Each story has one `Category: <name>` line after its story sentence, one of: feature, bug, security, ux, ui, tidy-up, test, ci, docs.
`- [?]` items are follow-ups the factory proposed: change `[?]` to `[ ]` to approve one, or delete the line and its file.
`- [h]` items are tasks for you. `(after: #3)` waits until item 3 is done; `(after: Times#5)` names another project's item.
- [x] [#1](backlog/001-move-roomkit-into-its-own-repository.md) Move RoomKit into its own repository with CI and a release workflow → 431-roomkit-own-repo.fba5df193b59469fbd65fb747d088dcf
- [x] [#2](backlog/002-release-roomkit-v1-0-0-and.md) Release RoomKit v1.0.0 and give ControlRoom and PlayRoom read access to the package (after: #1)
- [x] [#3](backlog/003-keep-the-github-packages-token-off.md) Keep the GitHub Packages token off the nuget push command line → 434-nuget-token-off-cmdline.a2c01aa145d94d0b8d1c7dc4cce77c33
- [x] [#4](backlog/004-bring-the-accesstoken-and-projectgit-source.md) Bring the AccessToken and ProjectGit source-scan tests over from ControlRoom → 440-source-scan-tests.9982c43b979e4092badf81796391071e
- [x] [#5](backlog/005-let-host-apps-hook-into-job.md) Let host apps hook into job-count loads and live change checks → 441-host-hook-registry.788d4a25e68b491789f7bf277df98fe8
- [x] [#10](backlog/010-show-an-app-badge-on-the.md) Show an app badge on the home-screen icon from a push payload → 450-app-badge-from-push.ac68c852ba1d4128a06b3ef139c10f64
- [x] [#6](backlog/006-release-roomkit-0-2-0-with.md) Release RoomKit 0.2.0 with the host hooks and app badge (after: #5; #10)
- [x] [#9](backlog/009-mark-the-push-login-check-tests.md) Mark the push login check tests as skipped on Windows → 452-skip-login-tests-windows.d3c6416a9ef5463a82c8453bdcec7f15
- [x] [#8](backlog/008-narrow-the-jq-error-output-of.md) Narrow the jq error output of the GitHub Packages login check → 453-narrow-jq-login-output.31198b44615f443ea2acd58283e4a21a
- [x] [#11](backlog/011-skip-the-ci-tests-for-backlog.md) Skip the CI tests for backlog and lessons changes (after: factory#85) → 478-skip-ci-backlog-lessons.a3b2facacfb140c9822e6b75cb113223
- [x] [#12](backlog/012-let-a-host-set-the-app.md) Let a host set the app badge on the pushes the server sends → 479-push-badge-api.5bba845adb75430bb6b00dceb3c75d05
- [x] [#13](backlog/013-report-the-updater-last-check-as.md) Report the updater last check as lastCheck in GET /api/update → 480-updater-last-check.56efae52ec1749feb4865da7a81a5b84
- [x] [#14](backlog/014-bound-the-wait-on-a-host.md) Bound the wait on a host badge source before each push → 482-badge-source-timeout.9ae7d5f75430480bad6acb57678e4b4e
- [x] [#15](backlog/015-let-drop-remove-approved-backlog-items.md) Let Drop remove approved backlog items too → 493-drop-approved-items.833a847fb22a42529e098f713377cb6f
- [ ] [#16](backlog/016-name-the-waiting-item-when-a.md) Name the waiting item when a drop is refused
- [x] [#17](backlog/017-prereleases-on-every-develop-commit.md) Prereleases on every develop commit → 510-develop-prereleases.7aa87d4720e540008e3d211832990110
- [ ] [#18](backlog/018-read-the-backlog-through-the-factory.md) Read the backlog through the factory's job.py (after: factory#115)
- [ ] [#19](backlog/019-close-the-tag-window-before-gh.md) Close the tag window before gh release create
- [ ] [#20](backlog/020-hook-that-tells-a-page-the.md) Hook that tells a page the backlog or weekly plan changed
- [x] [#21](backlog/021-weekly-plan-resolver-in-roomkit.md) Weekly plan resolver in RoomKit → 554-weekly-plan-resolver.410d47113706488c9dd87adcea36b668
- [x] [#22](backlog/022-skip-linked-project-folders-in-the.md) Skip linked project folders in the week resolver → 564-skip-linked-project-folders.9c9002da5385471ca1c774c62a5f5dcc
- [?] [#23](backlog/023-cancellation-token-for-the-week-plan.md) Cancellation token for the week plan reader

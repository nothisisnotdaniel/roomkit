# Security checklist

Security points of this project: a spec turns those that apply into ACs, and a build checks its diff against each.

- Open a file or folder once and check the opened handle (no link, expected type); never check a path or tag and then use it by name later.

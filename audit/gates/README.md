# Accepted gates

`leana-evidence approve` writes `<gate>/<commit>/r<revision>/` here:

- `manifest.json`: the commit, toolchain, spec revision, commands, results and file digests.
- `archive.json`: the name, size and SHA-256 of the bundle, and the stores that hold it.
- `validation-<store>.json`: what the independent reviewer found in that store's copy.
- `approval.json`: who approved the bundle, and where.

No gate has been accepted yet.

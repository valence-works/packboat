# Score experiment · Harbor Notes and MongoDB

Can an independent publisher connect two unchanged images without a Packboat-specific format? Yes, with [Score](https://docs.score.dev/docs/score-specification/score-spec-reference/) and a [score-compose provisioner](https://docs.score.dev/docs/score-implementation/score-compose/resources-provisioners/).

- The [workload](harbor-notes.score.yaml) knows the application's three environment variables and its database name. The driver fixes port 27017 and authenticates against admin. A generic document store would be insufficient.
- The [independent provisioner](provisioners/mongodb.provisioners.yaml) knows the official MongoDB image, initialization, private hostname, volumes and health check. It accepts a database name, with no reference to Harbor Notes. The application user has readWrite on that database only.
- The operator supplies the app image and two different passwords at deployment. The workload and rendered Compose file contain references. The test uses disposable environment variables. Docker operators can inspect them. Never publish resolved Compose output, Score state or credentials.

## Reproduce locally

Use Node 22+, local Docker Compose and [score-compose 0.52.0](https://github.com/score-spec/score-compose/releases/tag/0.52.0) on PATH. From the repository root, build the sample only if you need it.

```sh
docker build -t packboat-harbor-notes:local samples/harbor-notes
node samples/score/verify.mjs
```

Set NOTES_IMAGE to reuse another local reference to this image. If Docker has exhausted its default pools, set SCORE_TEST_SUBNET to a free private /28. The [test](verify.mjs) uses a private temporary directory and an internal network, pins Score’s one-shot Alpine helper, and removes its own project and volumes. No Packboat instance or host port is required.

## Observed locally · 21 December 2026

On Linux ARM64 via OrbStack and Compose 5.5.0, the existing local Harbor Notes image (index c7519780389c) ran against the official MongoDB 8.0.40 image (index 409c6c0c6251, platform 6661e5c4a860).

1. Generation with built-ins disabled failed on the missing resource `mongodb.default#harbor-notes.store`. Installing just the independent file with `score-compose init --no-default-provisioners --no-sample --provisioners <path>` resolved the same workload. The provider rejected a request for the admin database.
2. The app saved and read a note. MongoDB reported exactly the scoped role. Stopping MongoDB returned HTTP 503 through the still-running app.
3. Repeating generation and recreating both containers with the original volumes and credentials recovered the note. MongoDB initialization runs only on empty storage. Changing a variable alone cannot rotate that account.
4. A separate generation using the bundled MongoDB provisioner also succeeded. That template passes its bootstrap credentials to the consumer. Only the independent provider was run.

## Implications for the composer

`score-compose provisioners list --format json` exposes type, class, parameters and output names. `resources list --format json` exposes the resource UID and output names. Workload references identify the consumer and the Compose resource label identifies the provider. This is enough to draw this connection without parsing credentials. Keep unresolved requirements visible. Select provisioners explicitly since file order can otherwise decide a match.

The Score workload is portable. The provisioner is implementation-specific and can generate executable initialization files and bind mounts. Keep it in a trusted operator environment. The Packboat runner has a narrower policy. It must not execute arbitrary catalog templates. This experiment establishes neither registry discovery nor a safe automatic import into Packboat. Output names alone do not describe secret sensitivity, protocol compatibility or ownership. Test another workload and a Kubernetes implementation before proposing any new shared schema.

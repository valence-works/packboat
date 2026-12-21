# One release in two environments

A project builder has a running Development instance and wants to try the same application in Staging. Show each installed environment under the release in Build plan. Keeping both visible lets the builder compare readiness without switching context.

    Published release and image digests
      Development · Ready     → binding, consumers, endpoint, refresh or remove
      Staging     · Choose DB → review binding and consumers → deploy or cancel

Use the existing project permissions and local deployment controls. Make every operation specific to a placement. Changing a selection clears its approval. A grant or confirmation from another environment must fail. A failure or removal in one environment must leave the other running. Keep the existing deployment and release visible across reloads. If no placement is configured, explain what is missing.

Verify keyboard review, cancellation, narrow layout, independent status and removal confirmation, exact release and runtime image digests, isolated PostgreSQL writes and restart readback in both environments.

## Try it locally

Sign in as the Contoso developer and open **hello-host → Build plan → Essentials + Decisions**. Expand **Images** to inspect the shared image reference. Each environment shows its own binding, consumers, status and server readiness link. Refresh each separately. **Remove deployment** names the environment before confirmation. It leaves the database and release in place. A fresh deployment needs an approved empty database.

## Reproduce

Start with the [local release and Development deployment](../release-bindings/README.md). Set `ACS` to the ACS checkout used there. The operator adds a second local placement once. This step does not contact Studio, build an image or publish a release. If necessary set `PACKBOAT_PILOT_SUBNET_STAGING` to an available Docker subnet.

```sh
org=22222222-2222-4222-8222-222222222221
project=22222222-2222-4222-8222-222222222222
build=beae5ee8-48f2-44c5-85ad-bf04663a0415
python3 -B tools/RequirementsPilot/release.py "$ACS" "$PWD/.artifacts/dev" "$org" "$project" "$build" --add-environment Staging
```

Reload the project. Under **Staging**, choose an empty database and select **Review deployment → Deploy release**. Alternatively use the first command below to perform the same steps in a signed-in browser. The last command writes sample workflows and decisions and restarts the two application containers one at a time.

```sh
node tests/release-bindings.mjs --staging --deploy
node tests/release-bindings.mjs
python3 -B tools/RequirementsPilot/verify-environments.py "$ACS" "$PWD/.artifacts/dev" "$org" "$project" "$build"
```

## Verified locally on Linux ARM64 containers

The original Development container remained in place while the runner pulled the same pinned server image for Staging. The registry manifest, configuration, image manifest and evidence matched their digests. The release receipt, lock, requirements and build receipt remained byte-identical. The runner retains the original Docker scope for the first placement and appends the placement ID for each additional one. Reviews and removal confirmations are scoped to that deployment. Operator settings and grants stay outside the release.

In the [observed run](observation.json), both environments executed Write Line and Purchase Approval with zero incidents. Each returned Automatic for 500 using the same decision content hash. Each database held its own executions, output and decision version. Neither contained the other environment's tested records. Both servers passed API readback after independent restarts. The other server's start time stayed unchanged each time.

Signed-in checks covered keyboard review, cancellation, stale database approvals, unknown and missing placements, a database selection and removal confirmation from the other environment, cross-organization denial, reload and a 375-pixel viewport. Removal was cancelled to leave both deployments running. Core + Scheduling retained both existing containers.

These are two local placements on one Docker engine. They share a trusted application profile and have separate PostgreSQL containers, internal database networks, credentials and host secrets. Database storage is disposable and is lost when the database container stops. This pilot adds no hosted deployment, migration or in-place rebinding.

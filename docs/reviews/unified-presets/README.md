# Author a build from an installed preset

A project builder opens Build plan, chooses a preset and adds an optional capability. They need to know what changes and which connections deployment will require before starting an image build.

    Application preset [ installed selection ▾ ]
    Included targets and features
    [ ] Optional capability
    Review plan
    → Changes by target · logical connections and their consumers
    → Build reviewed plan
    → Verified images · requirements download · review release

Use one panel on desktop and a single column on mobile. Changing intent clears approval. Keep the latest build per preset and project. A preset with no requirements keeps its existing path. Physical bindings stay in deployment. Existing releases and environment grants remain independent of new builds.

Check both variants, switching, stale approvals, verified downloads, release review and narrow layout against a signed-in local project.

## Try it locally

1. Open **Workbench → hello-host → Build plan** as a Contoso builder. Choose **Elsa Essentials** under **Application preset**. Use **Configure preset** if a build already exists.
2. Review with **Route purchase approvals** clear, then select it and review again. The baseline uses 76 features. Decisions adds five and shares the logical PostgreSQL connection `primary` with Workflows. Both variants use the packages in the base image.
3. Choose **Build images**. On completion, download **Application requirements** or **Review release**. Publication and deployment require separate actions. No database or credentials are selected here.
4. Switch to **Elsa Core** to return to its own build and release history. The previously imported build retains its own environment grants below the preset panel.

[Desktop review](review.png) · [375 px review](narrow.png)

## Install a second preset

Start with the [existing pilot installation](../preset-authoring/README.md). Use trusted operator inputs from a qualified Studio build with an offline base layout, its original profile and the locked baseline output. The installer reads the host projection and validates both intents with the same Keelchart CLI used by the runner. Keep the installation read-only to builders.

```sh
python3 tools/PresetPilot/install-requirements.py "$STUDIO_PROFILE" "$VERIFIED_BUILD" "$BASELINE_OUTPUT" "$Runner__PresetRoot"
node tests/preset-authoring.mjs --requirements
```

The build directory contains Studio's `input/composition` documents, recipe, target context, bases and `output` lock and requirements. The baseline output contains the lock produced by building the unmodified profile recipe. The operator supplies a unique preset ID and a qualified baseline and optional selection. The browser only submits the ID and selected capability IDs. Keelchart verifies the logical plan before approval and generates the requirements manifest against Rivetline's verified image digests. Packboat checks the manifest hash again for downloads and release preparation. The preset and application identities can differ.

## Local evidence

With `--requirements --build` the signed-in test queued four new Linux ARM64 builds, reloaded during execution and checked the downloads. Both Essentials variants reached release review without publication. The existing Development and Staging instances stayed ready. A new release needs its own operator-approved deployment profile and database grants.

| Preset and selection | Build | Server image digest prefix | Consumers of primary |
| --- | --- | --- | --- |
| Essentials | `19c2c3fd` | `7240a7903301` | Workflows |
| Essentials with Decisions | `bcdd69d5` | `6585dd2bbe5f` | Decisions, Workflows |
| Core | `f0a0b3f9` | `125d82d88b4b` | None |
| Core with Scheduling | `93c98166` | `1433a75cbb6b` | None |

The Decisions image digest matched Studio build `beae5ee8`. The distribution lock and application requirements matched byte for byte. Both Core builds produced the same Studio image digest. The test rejected cross-project access, unsupported selections and approvals reused after changing intent.

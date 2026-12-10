# PB-REL-EVID-01: passive evidence index prototype

**NOT QUALIFIED.** This slice is a synthetic-only index format and offline consistency check, not a producer or a release gate. It reads one local JSON fixture, performs no network calls, does not follow evidence locators or verify evidence bytes, and cannot authorize a build, signing, publication, deployment or acceptance. Do not provide real or private evidence. All SY-R01–05 remain open. Historical CI or static acceptance is not a substitute for artifact evidence.

## Local synthetic checks

From the repo root with existing Python 3 (standard library only):

```sh
python3 -B eng/release-evidence/validate.py eng/release-evidence/fixtures/example.json
python3 -B -m unittest discover -s eng/release-evidence -p 'test_*.py' -v
```

Exit zero means shape and internal consistency only; exit nonzero means the input does not meet the prototype format or cannot be read. The example uses invented digest strings and symbolic `synthetic:` locators, not deployable identities. The validator does not authenticate the synthetic designation. Keep real evidence out of this prototype.

## Version 1 prototype contract

Exact fields are illustrated by `eng/release-evidence/fixtures/example.json`; unknown fields and duplicate JSON keys are rejected. All identities are lowercase fixed-length hexadecimal: Git commit/tree (40 characters) and SHA-256 (`sha256:` plus 64 characters). The source records recipe, workflow and tool digests as examples, not approved pins. Gates each contain an ID, an OPEN/BLOCKED status, a reason and accountable owner. There are three distinct subjects (Portal, Worker, Runner), each Linux/amd64, each with a distinct subject digest. Materials have a per-subject unique ID, a classification (shipped, build-only, external, runtime-fetched), an expected lock digest and an observed digest. A mismatch is rejected; a matching example does not demonstrate locked resolution or completeness. Each subject includes manifest, graph, SBOM, license, provenance and test evidence descriptors, each bound to the same subject digest and a unique symbolic locator with an example checksum. Each subject separately records SY-R01–05 with status OPEN/BLOCKED, reason and owner. No PASS schema is provided.

## Missing qualification gates (not instructions to execute)

| Gate | Required separate evidence; current status OPEN/BLOCKED |
| --- | --- |
| Custody | Exact ownership/overlap disposition for recipe, locks and future workflow. This slice does not alter them. |
| Locked entry | Exact source/tree and effective tracked build context; reviewed exclusions/generated content; approved workflow/tools; compatible immutable OCI stage and copied SDK/CLI/buildx identities, Linux/amd64 child manifests, preserved ARM64 selection. Each Portal/Worker/Runner publish's effective TFM/RID/project graph and lock enforcement including applicable transitive projects; npm lock enforcement, native/transitive apt and Pulumi CLI/provider asset identities, no unexpected drift. |
| Runner entitlement / retention | Named authorized operator, qualified private isolated runner, confirmed zero incremental spend and quota, approved private storage/publisher scope and retention/QA read route. |
| Signer / rights | Approved signer and trust policy; exact material internal-use clearance, authoritative licenses/notices and obligation dispositions. No commercial clearance inferred. |
| Independent QA / protected review | Fresh exact-head review, independent QA and required CI, protected authorized merge. No gate is waived by synthetic tests. |
| Qualification | Separately authorized single private non-deployed generation of three Linux/amd64 subjects after entry lock verification. No diagnostic/rebuild authorized; ARM64 qualification and strict reproducibility remain unverified. |

A future real-evidence contract must be separately reviewed. Bind actual immutable artifact/platform/storage references, source/tree/context, workflow/run/attempt/builder/tool identities and actual locked resolution observations; record each evidence file checksum, producer/time, verification method, reviewed exclusions, gaps/owner and ETA. Independently verify actual artifact bytes, platform/contents, BOM and resolved/shipped inventory, tests bound to the produced subject, signed provenance and publisher attestations against approved trust, and full license/rights obligations. Do not treat prototype digest equality or schema validity as proof of any of these. Mark missing/unavailable evidence explicitly, reopen affected reviews on identity drift, and retain separate per-subject/criterion QA receipts. Owner acceptance is separate from QA and is not a public release or C01 advancement.

| Criterion | Remains open pending independent real evidence |
| --- | --- |
| SY-R01 | Artifact-bound, reconciled SBOM and content inventory |
| SY-R02 | Trusted source, run, test and artifact identity chain |
| SY-R03 | Signature, provenance and publisher trust verification |
| SY-R04 | Authoritative licenses, notices and applicable fulfillment |
| SY-R05 | Origin, terms, rights and obligations disposition |

Scope: only new files under `eng/release-evidence/` and `docs/release-evidence/`. No changes to product behavior, workflow activation, build recipe, dependencies, staging or release. The pinned reference is `a9991c50eb5ba2e0f9bc8f3b59b5b882e2133b19`. Incumbent claims remain retained.

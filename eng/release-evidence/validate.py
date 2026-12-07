"""Offline, synthetic packet index checks; not an evidence or trust verifier."""

import argparse
import json
import re
from pathlib import Path

ROLES = {"portal", "worker", "runner"}
CRITERIA = {f"SY-R0{i}" for i in range(1, 6)}
GATES = {"custody", "locked-entry", "runner-entitlement", "retention", "signer",
         "rights", "independent-qa", "protected-review", "qualification"}
EVIDENCE_KINDS = {"manifest", "graph", "sbom", "license", "provenance", "test"}


class Invalid(ValueError):
    pass


def require(condition, message):
    if not condition:
        raise Invalid(message)


def fields(obj, names, location):
    require(type(obj) is dict and set(obj) == set(names.split()),
            f"{location}: unexpected or missing fields")


def text(value, location):
    require(type(value) is str and bool(value.strip()), f"{location}: expected nonempty text")


def digest(value, location, pattern=r"sha256:[0-9a-f]{64}"):
    require(type(value) is str and re.fullmatch(pattern, value) is not None,
            f"{location}: invalid immutable identity")


def rows(value, location):
    require(type(value) is list, f"{location}: expected array")
    return value


def unique(seen, key, location):
    require(key not in seen, f"{location}: duplicate identity")
    seen.add(key)


def gap(row, location):
    require(row["status"] in ("OPEN", "BLOCKED"), f"{location}: must remain OPEN or BLOCKED")
    text(row["reason"], f"{location}.reason")
    text(row["owner"], f"{location}.owner")


def validate(packet):
    fields(packet, "schema mode source gates subjects", "packet")
    require(type(packet["schema"]) is int and packet["schema"] == 1,
            "packet: unsupported schema")
    require(packet["mode"] == "synthetic-only", "packet: synthetic-only mode required")
    source = packet["source"]
    fields(source, "commit tree recipe workflow tool", "source")
    for key in ("commit", "tree"):
        digest(source[key], f"source.{key}", r"[0-9a-f]{40}")
    for key in ("recipe", "workflow", "tool"):
        digest(source[key], f"source.{key}")
    seen = set()
    for row in rows(packet["gates"], "gates"):
        fields(row, "id status reason owner", "gate")
        text(row["id"], "gate.id")
        require(row["id"] in GATES, "gate: unknown id")
        unique(seen, row["id"], "gate")
        gap(row, "gate")
    require(seen == GATES, "gates: incomplete coverage")

    roles, subjects, locators = set(), set(), set()
    for subject in rows(packet["subjects"], "subjects"):
        fields(subject, "role platform digest materials evidence criteria", "subject")
        role = subject["role"]
        text(role, "subject.role")
        require(role in ROLES, "subject: unknown role")
        unique(roles, role, "subject role")
        require(subject["platform"] == "linux/amd64", f"{role}: unexpected platform")
        digest(subject["digest"], f"{role}.digest")
        unique(subjects, subject["digest"], "subject digest")
        material_ids = set()
        for material in rows(subject["materials"], f"{role}.materials"):
            fields(material, "id expected observed classification", "material")
            text(material["id"], "material.id")
            unique(material_ids, material["id"], f"{role} material")
            require(material["classification"] in ("shipped", "build-only", "external", "runtime-fetched"),
                    f"{role}: invalid material classification")
            digest(material["expected"], "material.expected")
            digest(material["observed"], "material.observed")
            require(material["expected"] == material["observed"], f"{role}: material digest drift")
        require(bool(material_ids), f"{role}: missing example material")
        kinds = set()
        for evidence in rows(subject["evidence"], f"{role}.evidence"):
            fields(evidence, "kind locator checksum subject", "evidence")
            text(evidence["kind"], "evidence.kind")
            require(evidence["kind"] in EVIDENCE_KINDS, "evidence: unknown kind")
            kinds.add(evidence["kind"])
            require(type(evidence["locator"]) is str and
                    re.fullmatch(r"synthetic:[a-z0-9][a-z0-9-]*", evidence["locator"]) is not None,
                    "evidence: expected synthetic locator")
            unique(locators, evidence["locator"], "evidence locator")
            digest(evidence["checksum"], "evidence.checksum")
            require(evidence["subject"] == subject["digest"], "evidence: subject mismatch")
        require(kinds == EVIDENCE_KINDS, f"{role}: incomplete example evidence kinds")
        criteria = set()
        for criterion in rows(subject["criteria"], f"{role}.criteria"):
            fields(criterion, "id status reason owner", "criterion")
            text(criterion["id"], "criterion.id")
            require(criterion["id"] in CRITERIA, "criterion: unknown id")
            unique(criteria, criterion["id"], f"{role} criterion")
            gap(criterion, "criterion")
        require(criteria == CRITERIA, f"{role}: incomplete criteria")
    require(roles == ROLES, "subjects: incomplete role coverage")


def object_pairs(pairs):
    obj = {}
    for key, value in pairs:
        require(key not in obj, "JSON: duplicate key")
        obj[key] = value
    return obj


def load(text_value):
    return json.loads(text_value, object_pairs_hook=object_pairs,
                      parse_constant=lambda _: invalid_constant())


def invalid_constant():
    raise Invalid("JSON: nonstandard constant")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("fixture", type=Path, help="local synthetic JSON fixture only")
    args = parser.parse_args()
    try:
        validate(load(args.fixture.read_text(encoding="utf-8")))
    except (OSError, ValueError, RecursionError) as error:
        parser.exit(1, f"Invalid synthetic index: {error}\n")
    print("Synthetic structure and consistency OK; no real evidence verified; all gates remain open.")


if __name__ == "__main__":
    main()

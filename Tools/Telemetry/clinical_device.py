#!/usr/bin/env python3
"""PulmoTrainer research sessions: offline checks, Python 3.10+.

  python clinical_device.py verify EXPORTED.zip
  python clinical_device.py verify UNPACKED_DIRECTORY

Legacy builds only (requires adb):

  python clinical_device.py [-s SERIAL] status
  python clinical_device.py [-s SERIAL] assign PT-001
  python clinical_device.py [-s SERIAL] collect NEW_DIRECTORY
  python clinical_device.py verify NEW_DIRECTORY

Verify reads ZIPs in place without extraction. Keep schema.csv alongside this script.
Use only issued study codes, never names or other identifying information.
Close the app before assign/collect. Collect copies session files to a new
directory and verifies them. Verify also accepts a single session directory.
Exit: 0 clean, 1 review needed, 2 command or device error.
"""

import argparse
from collections import Counter
import csv
from datetime import datetime
import hashlib
import json
import math
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import uuid
import zipfile
import zlib


PACKAGE = "com.PlayLab.PulmoTrainerVR"
ROOT = f"/sdcard/Android/data/{PACKAGE}/files"
ASSIGNMENT = ROOT + "/participant.txt"
TELEMETRY = ROOT + "/Telemetry"
CODE = re.compile(r"(?=.*[0-9])[A-Z][A-Z0-9_-]{1,23}")
SESSION = re.compile(r"[0-9a-f]{32}")
EVENTS, FRAMES, STATUS = "events.csv", "frame_telemetry.csv", "session.status"
FAILED = "recording.failed"
GAMES = {"Rocket", "Candle", "Inhaler"}
MANIFEST = "export_manifest.json"
PARTICIPANT = "participant.json"
SCHEMA = Path(__file__).with_name("schema.csv")


def require(condition, message):
    if not condition:
        raise ValueError(message)


def adb(*args, serial=None, allow_false=False):
    cmd = ["adb"] + (["-s", serial] if serial else []) + list(args)
    result = subprocess.run(cmd, capture_output=True, timeout=600 if args[0] == "pull" else 30)
    if allow_false and result.returncode == 1 and not result.stdout and not result.stderr:
        return None
    if result.returncode:
        raise ValueError(f"adb {' '.join(args[:2])} failed; check authorization, storage and connection")
    return result.stdout.decode("utf-8")


class Device:
    def __init__(self, requested):
        devices = [line.split() for line in adb("devices").splitlines()]
        candidates = [d[0] for d in devices if len(d) >= 2 and d[1] == "device"
                      and (requested is None or d[0] == requested)]
        require(len(candidates) == 1, "Select one authorized device: adb devices, then -s SERIAL")
        self.serial = candidates[0]
        require(self.shell("pm", "path", PACKAGE).startswith("package:"), "Install the app first")

    def shell(self, *args, allow_false=False):
        # Only constants and validated GUIDs go to the Android shell.
        return adb("shell", *args, serial=self.serial, allow_false=allow_false)

    def running(self):
        output = self.shell("pidof", PACKAGE, allow_false=True)
        if output is None:
            return False
        require(output.split() and all(pid.isdigit() for pid in output.split()), "Cannot check app state")
        return True

    def stopped(self):
        require(not self.running(), "Close PulmoTrainer before assigning or collecting")

    def participant(self):
        if self.shell("test", "-f", ASSIGNMENT, allow_false=True) is None:
            return "unassigned"
        code = self.shell("cat", ASSIGNMENT).lstrip("\ufeff").strip()
        if not code:
            return "unassigned"
        return code if CODE.fullmatch(code) else "invalid"

    def sessions(self):
        if self.shell("test", "-d", TELEMETRY, allow_false=True) is None:
            return []
        return sorted(s for s in self.shell("ls", "-1", TELEMETRY).splitlines() if SESSION.fullmatch(s))

    def assign(self, code):
        self.stopped()
        self.shell("mkdir", "-p", ROOT)
        tmp = ASSIGNMENT + "." + uuid.uuid4().hex + ".tmp"
        with tempfile.TemporaryDirectory() as folder:
            local = Path(folder) / "code"
            local.write_bytes(code.encode("ascii"))
            try:
                adb("push", str(local), tmp, serial=self.serial)
                require(self.shell("cat", tmp) == code, "Staged assignment mismatch")
                self.stopped()
                self.shell("mv", "-f", tmp, ASSIGNMENT)
            finally:
                self.shell("rm", "-f", tmp)
        require(self.participant() == code, "Assignment read-back mismatch")
        print(f"{self.serial}: assigned {code}")

    def collect(self, dest):
        self.stopped()
        sessions = self.sessions()
        require(sessions, "No session folders found")
        dest.mkdir(parents=True, exist_ok=False)
        for sid in sessions:
            local, remote = dest / sid, f"{TELEMETRY}/{sid}"
            local.mkdir()
            names = self.shell("ls", "-1", remote).splitlines()
            for name in (EVENTS, FRAMES, STATUS, FAILED):
                if name in names:
                    adb("pull", f"{remote}/{name}", str(local / name), serial=self.serial)
        self.stopped()
        print(f"{self.serial}: copied {len(sessions)} session(s) to {dest}")
        return verify(dest)


def read_schema():
    headers = {FRAMES: [], EVENTS: []}
    with SCHEMA.open(encoding="utf-8-sig", newline="") as file:
        for item in csv.DictReader(file, strict=True):
            if item["file"] in headers:
                headers[item["file"]].append(item["column"])
    for header in headers.values():
        require(header and len(set(header)) == len(header), "Invalid schema.csv")
    return headers


def read_status(folder):
    path = folder / STATUS
    if not path.exists():
        return {"state": "Unconfirmed", "reason": "MissingStatus"}
    fields = {}
    for line in path.read_text(encoding="utf-8-sig").splitlines():
        key, sep, value = line.partition("=")
        require(sep and key not in fields, "Malformed session.status")
        fields[key] = value
    require(list(fields) == ["sessionId", "participantCode", "sessionNumber", "state", "reason"]
            and fields["sessionId"] == folder.name, "Missing/mismatched session.status fields")
    require(fields["state"] in {"Completed", "Interrupted", "NotStarted", "Unconfirmed", "Failed"},
            "Unknown session.status state")
    require(not fields["participantCode"] or CODE.fullmatch(fields["participantCode"]), "Invalid study code")
    require(not fields["sessionNumber"] or re.fullmatch("[1-9][0-9]*", fields["sessionNumber"]),
            "Invalid session number")
    require(bool(fields["sessionNumber"]) == bool(fields["participantCode"]), "Incomplete assignment")
    require(re.fullmatch("[A-Za-z0-9_]+", fields["reason"]), "Invalid session reason")
    return fields


def seconds(raw, label):
    try:
        number = float(raw)
    except ValueError:
        raise ValueError(f"{label}: invalid time") from None
    require(math.isfinite(number) and number >= 0, f"{label}: invalid time")
    return number


def rows(path, header, identity, event_stamps):
    """Check rows as a stream. Unity frame indices may have gaps; events can share a frame."""
    frames = path.name == FRAMES
    last_index, last_stamp, last_observed = -1, None, -1
    # CsvRow always terminates a record. A cut within its last cell may still parse.
    # Exported ZIPs already had their final byte checked during the hash pass.
    if not isinstance(path, zipfile.Path):
        with path.open("rb") as binary:
            require(binary.seek(0, 2) > 0, f"{path.name}: empty file")
            binary.seek(-1, 2)
            require(binary.read(1) == b"\n", f"{path.name}: truncated record")
    with path.open(encoding="utf-8-sig", newline="") as file:
        reader = csv.reader(file, strict=True)
        require(next(reader, None) == header, f"{path.name}: header differs from schema.csv")
        for values in reader:
            label = f"{path.name}:{reader.line_num}"
            require(len(values) == len(header), f"{label}: wrong column count")
            row = dict(zip(header, values))
            require(row["sessionId"] == path.parent.name and row["schemaVersion"] == "2.0",
                    f"{label}: session or schema mismatch")
            for key in ("participantCode", "participantStatus", "sessionNumber", "sessionStartUtc",
                        "runStartUtc", "appVersion"):
                if key != "sessionStartUtc" or row[key]:
                    require(identity.setdefault(key, row[key]) == row[key], f"{label}: inconsistent {key}")
            require(re.fullmatch("[0-9]+", row["frameIndex"]), f"{label}: invalid frame index")
            index = int(row["frameIndex"])
            stamp = seconds(row["elapsedTimeSec"], label)
            require(index >= last_index and (last_stamp is None or stamp >= last_stamp),
                    f"{label}: frame/time order")
            observed = seconds(row["frameCaptureElapsedSec" if frames else "eventTimeSec"], label)
            require(observed >= last_observed, f"{label}: observation time order")
            if frames:
                require(observed >= stamp and event_stamps.get(index, stamp) == stamp, f"{label}: frame timestamp")
                require(index > last_index, f"{label}: duplicated frame")
                if last_stamp is None:
                    require(not row["deltaTimeSec"], f"{label}: unexpected first delta")
                else:
                    require(math.isclose(seconds(row["deltaTimeSec"], label), stamp - last_stamp,
                                         abs_tol=1e-8), f"{label}: frame delta mismatch")
            else:
                require(event_stamps.setdefault(index, stamp) == stamp, f"{label}: conflicting timestamps")
            last_index, last_stamp, last_observed = index, stamp, observed
            yield row, index, label


def check_session(folder, headers, status):
    identity = {k: status[k] for k in ("participantCode", "sessionNumber") if k in status}
    event_stamps = {}
    starts, ends, results = {}, {}, set()
    attempts, events, scores = Counter(), Counter(), Counter()
    finished, interrupted = set(), set()
    active = None
    measured, calibrated = 0, False
    state = status["state"]
    for row, index, label in rows(folder / EVENTS, headers[EVENTS], identity, event_stamps):
        name, aid = row["eventType"], row["attemptId"]
        game, stage = row["gameId"], row["stageIndex"]
        require(name and not events["SessionEnd"], f"{label}: missing event or event after SessionEnd")
        if not events:
            require(name == "SessionStart", f"{label}: missing SessionStart")
        events[name] += 1
        if name == "TrainingStarted":
            # The logger stamps this with the first attempt just before AttemptStart.
            require(aid == "1" and not starts, f"{label}: unexpected TrainingStarted")
            continue
        if name in ("TrainingCompleted", "TrainingInterrupted", "TrainingNotStarted", "TrainingUnconfirmed"):
            require(name == "Training" + state and events[name] == 1 and row["reason"] == status["reason"],
                    f"{label}: inconsistent training verdict")
        if name == "AttemptStart":
            require(active is None and aid == str(len(starts) + 1), f"{label}: attempt order")
            active = aid
            starts[aid] = (index, game, stage)
            attempts[game] += 1
        elif name == "AttemptEnd":
            require(aid and active == aid and starts[aid][1:] == (game, stage), f"{label}: unmatched end")
            ends[aid] = index
            if row["reason"] in ("StageTransition", "SceneExit", "SourceChanged", "SourceDestroyed"):
                interrupted.add(aid)
            active = None
        elif name == "AttemptResult":
            require(aid in ends and aid not in results and starts[aid][1:] == (game, stage),
                    f"{label}: unmatched or duplicate result")
            results.add(aid)
            if (game == "BreathTest" and stage == str(measured + 1)
                    and row["reason"] in ("NeutralHold", "MeasurementTimeout", "FlightLimit")):
                measured += 1
        elif name == "CalibrationApplied":
            calibrated = measured == 3
        elif name == "ScoreFinalized" and game in GAMES:
            require(stage == str(scores[game] + 1) and scores[game] < 5, f"{label}: stage order")
            require(aid in results and starts[aid][1:] == (game, stage), f"{label}: score attempt mismatch")
            scores[game] += 1
        elif name == "GameCompleted":
            require(game in GAMES and game not in finished and scores[game] == 5,
                    f"{label}: missing stage scores or duplicate game")
            finished.add(game)
        elif name == "TrainingCompleted":
            require(events["TrainingStarted"] == 1 and calibrated and finished == GAMES,
                    f"{label}: incomplete training")
        if aid:
            require(aid in starts, f"{label}: unknown attempt")

    frame_count = 0
    previous_sample = 0
    quality = Counter()
    for row, index, label in rows(folder / FRAMES, headers[FRAMES], identity, event_stamps):
        frame_count += 1
        sample = row["pressureSampleSequence"]
        valid = row["pressureSampleValid"] == "1"
        require(row["pressureSampleValid"] in ("0", "1") and
                valid == (row["pressureSampleStatus"] in ("Observed", "DeliveredOnly")),
                f"{label}: pressure validity")
        if row["attentionActive"] == "1":
            require(row["taskWindowActive"] == "1" or row["attemptId"], f"{label}: attention outside task")
            quality["tracked"] += 1
        if sample:
            require(re.fullmatch("[1-9][0-9]*", sample) and int(sample) >= previous_sample,
                    f"{label}: pressure sequence")
            received = seconds(row["pressureSampleElapsedSec"], label)
            age = seconds(row["pressureSampleAgeSec"], label)
            require(math.isclose(age, float(row["frameCaptureElapsedSec"]) - received, abs_tol=1e-8),
                    f"{label}: pressure sample age")
            unit = {"BLE": "Pa", "EditorSimulation": "SimulationUnit"}.get(row["inputSource"])
            require(unit and row["pressureUnit"] == unit and math.isfinite(float(row["rawPressure"])),
                    f"{label}: pressure source, unit or value")
            stale = age > seconds(row["pressureStaleAfterSec"], label)
            require(row["pressureSampleReused"] == str(int(int(sample) == previous_sample))
                    and row["pressureSampleStale"] == str(int(stale)) and not (stale and valid),
                    f"{label}: stale or reused pressure flags")
            quality["stale"] += stale
            if valid:
                quality[row["inputSource"]] += 1
            previous_sample = int(sample)
        else:
            require(not valid and not any(row[k] for k in ("pressureSampleAgeSec", "pressureSampleElapsedSec",
                    "pressureSampleReused", "pressureSampleStale", "rawPressure", "pressureUnit")),
                    f"{label}: missing sample sequence")
        require(valid or not row["normalizedPressure"], f"{label}: invalid pressure normalized")
        aid = row["attemptId"]
        if aid:
            require(aid in starts and starts[aid][0] <= index <= ends.get(aid, index)
                    and starts[aid][1:] == (row["gameId"], row["stageIndex"]),
                    f"{label}: incorrect frame attempt")
    require(events["SessionStart"] == 1, "Missing/duplicate SessionStart")
    # The verified completion is committed before the ending narration and app shutdown.
    require(events["SessionEnd"] or state == "Completed", "Missing SessionEnd")
    require(len(starts) == len(ends), "Unmatched AttemptStart/AttemptEnd")
    allowed = ("Assigned",) if identity["participantCode"] else ("Invalid", "Missing")
    require(identity["participantStatus"] in allowed, "Inconsistent participant status")
    times = ["runStartUtc"]
    if events["TrainingStarted"]:
        times.append("sessionStartUtc")
    for key in times:
        try:
            stamp = identity[key]
            datetime.strptime(stamp[:19], "%Y-%m-%dT%H:%M:%S")
            require(re.fullmatch(r"(?:\.[0-9]{1,7})?Z", stamp[19:]), key)
        except (KeyError, ValueError):
            raise ValueError(f"Missing/invalid {key}") from None
    require(events["TrainingStarted"] == int(bool(starts)) and events["TrainingCompleted"] == int(state == "Completed"),
            "Training events disagree with session.status")
    if state == "Completed":
        require(frame_count, "Missing training frames")
        require(identity["participantCode"] and identity["sessionNumber"], "Unassigned completion")
        require(not starts.keys() - results - interrupted, "Missing AttemptResult")
    if state == "Interrupted":
        require(events["TrainingInterrupted"] == 1, "Missing TrainingInterrupted")
    if state == "NotStarted":
        require(not events["TrainingStarted"], "Unexpected TrainingStarted")
    expected = {"BreathTest": 3, "Rocket": 5, "Candle": 15, "Inhaler": 15}
    if state == "Completed":
        require(all(attempts[g] >= n for g, n in expected.items()), "Fewer recorded attempts than scheduled")
    counts = ", ".join(f"{g}={attempts[g]}" for g in expected)
    extras = any(attempts[g] > n for g, n in expected.items())
    exit_status = "SessionEnd" if events["SessionEnd"] else "no SessionEnd after completion"
    return (f"{exit_status}; frames={frame_count} attempts={len(starts)}/{len(ends)} results={len(results)} "
            f"({counts})" + (" extra attempts" if extras else "") +
            f"; valid BLE frames={quality['BLE']} simulation={quality['EditorSimulation']} "
            f"stale={quality['stale']} attention={quality['tracked']} gazeLost={events['GazeLost']}")


def verify_sessions(root, participant=None, damaged=None):
    headers = read_schema()
    folders = [root] if SESSION.fullmatch(root.name) else sorted(
        (p for p in root.iterdir() if p.is_dir() and SESSION.fullmatch(p.name)), key=lambda p: p.name)
    require(folders, "No session folders found")
    errors, completed = 0, Counter()
    for folder in folders:
        description = "Unconfirmed"
        try:
            if damaged and folder.name in damaged:
                raise ValueError(damaged[folder.name])
            if participant and (folder / PARTICIPANT).exists():
                check_registration(folder / PARTICIPANT, participant)
            if (folder / FAILED).exists():
                description = "Failed"
                raise ValueError("recording.failed present")
            with (folder / EVENTS).open(encoding="utf-8-sig", newline="") as file:
                first = next(csv.DictReader(file, strict=True), {})
                if participant:
                    require(first.get("participantCode") == participant, "Events participant mismatch")
                if first.get("schemaVersion") == "1.0":
                    print(f"{folder.name}: legacy 1.0; no credit")
                    continue
            status = read_status(folder)
            if participant:
                require(status.get("participantCode", participant) == participant, "Status participant mismatch")
            state = status["state"]
            description = f"{state} ({status['reason']})"
            details = check_session(folder, headers, status)
            code = status.get("participantCode") or "unassigned"
            number = status.get("sessionNumber") or "-"
            print(f"{folder.name}: {code} #{number} {description} {details}")
            if state == "Completed":
                completed[(code, number)] += 1
            elif state != "NotStarted":
                errors += 1
        except (OSError, ValueError, csv.Error, KeyError, zipfile.BadZipFile, zlib.error) as error:
            print(f"{folder.name}: {description}; no credit: {error}", file=sys.stderr)
            errors += 1
    for (code, number), count in completed.items():
        if count > 1:
            print(f"{code} #{number}: duplicate completion; review required", file=sys.stderr)
            errors += 1
    print(f"Unique confirmed sessions: {sum(n == 1 for n in completed.values())}; issues: {errors}")
    return int(errors != 0)


def read_object(path):
    value = json.loads(path.read_text(encoding="utf-8-sig"))
    require(isinstance(value, dict), f"Invalid {path.name}")
    return value


def check_registration(path, code):
    data = read_object(path)
    require(data.get("participantCode") == code and
            f"{data.get('siteCode')}-{data.get('participantNumber')}" == code,
            "Registration participant mismatch")
    require(all(isinstance(data.get(k), str) and data[k].strip() for k in (
        "siteName", "deviceId", "diagnosis", "severity", "installationId", "registeredAtUtc",
        "phoneModel", "osVersion", "appVersion")), "Incomplete registration")
    uuid.UUID(data["installationId"])


def inventory(root):
    if isinstance(root, zipfile.Path):
        names = [info.filename for info in root.root.infolist() if not info.is_dir()]
    else:
        names = []
        for path in root.rglob("*"):
            require(not path.is_symlink(), "Unexpected link in export")
            if path.is_file():
                names.append(path.relative_to(root).as_posix())
    require(len({name.casefold() for name in names}) == len(names), "Duplicate export paths")
    for name in names:
        require(not any(part in ("", ".", "..") for part in name.split("/")) and
                "\\" not in name and ":" not in name, "Invalid export path")
    return set(names)


def verify_payload(path, entry):
    digest = hashlib.sha256()
    size, last = 0, None
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1024 * 1024), b""):
            digest.update(block)
            size += len(block)
            last = block[-1:]
    require(size == entry.get("size") and digest.hexdigest() == str(entry.get("sha256")).lower(),
            f"{path.name}: file size or SHA-256 mismatch")
    if path.name in (EVENTS, FRAMES):
        require(last == b"\n", f"{path.name}: truncated record")


def verify_export(root):
    names = inventory(root)
    require({MANIFEST, PARTICIPANT, "schema.csv"} <= names, "Missing manifest, registration or schema")
    manifest = read_object(root / MANIFEST)
    code = manifest.get("participantCode")
    require(isinstance(code, str) and CODE.fullmatch(code), "Invalid export participant")
    require(manifest.get("exportedAtUtc") and manifest.get("appVersion"), "Missing export metadata")
    entries = manifest.get("files")
    require(isinstance(entries, list) and all(isinstance(e, dict) and isinstance(e.get("path"), str)
            for e in entries), "Invalid export file list")
    expected = names - {MANIFEST}
    require(len(entries) == len(expected) and {e["path"] for e in entries} == expected,
            "Manifest inventory mismatch: missing, extra or duplicate files")
    damaged = {}
    for item in entries:
        name = item["path"]
        path = root / name
        try:
            verify_payload(path, item)
        except (OSError, ValueError, zipfile.BadZipFile, zlib.error) as exc:
            parts = name.split("/")
            if len(parts) < 3 or parts[0] != "Telemetry" or not SESSION.fullmatch(parts[1]):
                raise
            damaged[parts[1]] = str(exc)
        if name.startswith("Registrations/") and path.name == PARTICIPANT:
            check_registration(path, code)
    check_registration(root / PARTICIPANT, code)
    require((root / "schema.csv").read_text(encoding="utf-8-sig") == SCHEMA.read_text(encoding="utf-8-sig"),
            "Export schema differs from the local schema.csv")
    print(f"Export: {code}; files checked={len(entries)}; damaged session payloads={len(damaged)}")
    return verify_sessions(root / "Telemetry", code, damaged)


def verify(root):
    try:
        if root.is_file():
            with zipfile.ZipFile(root) as archive:
                return verify_export(zipfile.Path(archive))
        if (root / MANIFEST).exists() or (root / PARTICIPANT).exists() and (root / "Telemetry").exists():
            return verify_export(root)
        return verify_sessions(root)
    except (zipfile.BadZipFile, zlib.error, OSError, ValueError, KeyError, RuntimeError, EOFError) as error:
        print(f"Review required: {error}", file=sys.stderr)
        return 1


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("-s", "--serial", help="authorized serial shown by adb devices")
    commands = parser.add_subparsers(dest="action", required=True)
    commands.add_parser("status")
    commands.add_parser("assign").add_argument("code", metavar="CODE")
    commands.add_parser("collect").add_argument("dest", type=Path, metavar="DEST")
    commands.add_parser("verify").add_argument("dest", type=Path, metavar="ZIP_OR_LOCAL_DIR")
    args = parser.parse_args()
    if args.action == "verify":
        return verify(args.dest.resolve())
    if args.action == "assign":
        require(CODE.fullmatch(args.code),
                "Use an issued 2-24 character code: A-Z first, at least one digit, only A-Z, 0-9, - and _")
    device = Device(args.serial)
    if args.action == "collect":
        return device.collect(args.dest)
    if args.action == "assign":
        device.assign(args.code)
    else:
        code = device.participant()
        print(f"{device.serial}: app={'running' if device.running() else 'stopped'} "
              f"participant={code} session_folders={len(device.sessions())}")
        return int(not CODE.fullmatch(code))
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except (OSError, ValueError, csv.Error, KeyError, subprocess.TimeoutExpired) as exc:
        print(f"Error: {exc}", file=sys.stderr)
        sys.exit(2)

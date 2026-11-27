#!/usr/bin/env python3
"""Reproduce the narrow Android BLE picker fix with Python 3 (no dependencies).

Usage: python Tools/Bluetooth/disable_device_picker.py Assets/Plugins/Android/classes.jar

The vendor ships bytecode without Java source. Replace ONLY the Code attribute of
BLEBluetoothHelper.startCompanionScanning() with the equivalent of:

    private boolean startCompanionScanning() {
        isScanning = false;
        return false;
    }

Missing scan prerequisites must return control to the app, never open the
CompanionDeviceManager picker. Clearing the scan latch permits a later retry.
The normal scanner, GATT connection, subscriptions and all other classes remain
byte-for-byte unchanged. Refuse unknown vendor versions instead of guessing.
"""

import argparse
import hashlib
import io
from pathlib import Path
import struct
import zipfile


CLASS = "com/tony/bluetoothunityapi/BLEBluetoothHelper.class"
ORIGINAL_SHA256 = "58732623a260b9b42f8e064cdb5afb2432a9e7a2d61fd09bcf621da49d09de07"


def replace_picker(class_bytes):
    stream = io.BytesIO(class_bytes)

    def u2():
        return struct.unpack(">H", stream.read(2))[0]

    def u4():
        return struct.unpack(">I", stream.read(4))[0]

    if u4() != 0xCAFEBABE:
        raise ValueError("Not a Java class")
    stream.read(4)  # version
    pool = [None] * u2()
    index = 1
    while index < len(pool):
        tag = stream.read(1)[0]
        if tag == 1:
            pool[index] = (tag, stream.read(u2()))
        elif tag in (3, 4):
            stream.read(4)
        elif tag in (5, 6):
            stream.read(8)
            index += 1
        elif tag in (7, 8, 16, 19, 20):
            pool[index] = (tag, u2())
        elif tag in (9, 10, 11, 12, 17, 18):
            pool[index] = (tag, u2(), u2())
        elif tag == 15:
            stream.read(3)
        else:
            raise ValueError("Unknown constant pool tag: " + str(tag))
        index += 1

    def utf8(index):
        return pool[index][1]

    scan_fields = [i for i, entry in enumerate(pool)
                   if entry and entry[0] == 9
                   and utf8(pool[entry[1]][1]) == CLASS[:-6].encode()
                   and utf8(pool[entry[2]][1]) == b"isScanning"
                   and utf8(pool[entry[2]][2]) == b"Z"]
    if len(scan_fields) != 1:
        raise ValueError("Expected one BLE isScanning field reference")
    # iconst_0; putstatic isScanning; iconst_0; ireturn
    code = b"\x03\xb3" + struct.pack(">H", scan_fields[0]) + b"\x03\xac"
    # max_stack=1, max_locals=1, no exceptions or nested Code attributes.
    replacement = struct.pack(">HHI", 1, 1, len(code)) + code + b"\0\0\0\0"

    stream.read(6)  # access flags, this class, super class
    stream.read(u2() * 2)  # interfaces

    def attributes():
        result = []
        for _ in range(u2()):
            start = stream.tell()
            name, length = u2(), u4()
            body = stream.read(length)
            result.append((name, start, stream.tell(), body))
        return result

    for _ in range(u2()):  # fields
        stream.read(6)
        attributes()
    for _ in range(u2()):  # methods
        stream.read(2)
        name, descriptor = u2(), u2()
        attrs = attributes()
        if utf8(name) != b"startCompanionScanning" or utf8(descriptor) != b"()Z":
            continue
        for attr_name, start, end, body in attrs:
            if utf8(attr_name) != b"Code":
                continue
            if body == replacement:
                return class_bytes
            if hashlib.sha256(class_bytes).hexdigest() != ORIGINAL_SHA256:
                raise ValueError("Vendor class changed; review before patching")
            return (class_bytes[:start] + struct.pack(">HI", attr_name, len(replacement))
                    + replacement + class_bytes[end:])
    raise ValueError("Expected picker method was not found")


def patch_jar(path):
    original = path.read_bytes()
    with zipfile.ZipFile(io.BytesIO(original)) as source:
        patched = replace_picker(source.read(CLASS))
        if patched == source.read(CLASS):
            return False
        output = io.BytesIO()
        with zipfile.ZipFile(output, "w") as target:
            target.comment = source.comment
            for entry in source.infolist():
                target.writestr(entry, patched if entry.filename == CLASS
                                else source.read(entry.filename))
    path.write_bytes(output.getvalue())
    return True


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("jar", type=Path)
    args = parser.parse_args()
    print("Patched BLE picker fallback" if patch_jar(args.jar) else "Already patched")

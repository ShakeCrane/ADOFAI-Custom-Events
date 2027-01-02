#!/usr/bin/env python3
"""Machine freeze check for PEV storage syntax (Contract 1) with golden vectors.

The frozen snapshot lives in tools/abi/PEV.Storage-3.0.0.json. It covers the
@PEV2 action envelope, pev3 base64url payloads, the legacy pev2:/pev/<id> pair,
and UID/tag rules. The checker:
  1. verifies the snapshot constants against the Core implementation
     (EventInstanceData.cs, DecorationCarrier.cs, StableId.cs, LevelStorage.cs);
  2. executes every golden vector through a byte-for-byte Python mirror of the
     Core codec (same base64url alphabet/padding, strict UTF-8, duplicate-key
     rejection, payload field defaults, tag token splitting, legacy pair rules,
     UID allocation/uniqueness).

Run: python -B tools/check_storage_contract.py
"""
import argparse
import base64
import copy
import json
import re
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
BASELINE = REPO / "tools" / "abi" / "PEV.Storage-3.0.0.json"
EVENT_DATA_CS = REPO / "src" / "PEV.Core" / "Storage" / "EventInstanceData.cs"
CARRIER_CS = REPO / "src" / "PEV.Core" / "Storage" / "DecorationCarrier.cs"
STABLE_ID_CS = REPO / "src" / "PEV.Core" / "Util" / "StableId.cs"
LEVEL_STORAGE_CS = REPO / "src" / "PEV.Core" / "Storage" / "LevelStorage.cs"

COMMENT_PREFIX = "@PEV2 "
PEV3_PREFIX = "pev3:"
PEV2_PREFIX = "pev2:"
MARKER_PREFIX = "pev/"
DEFAULT_VERSION = "2.0.0"
CARRIER_TYPES = ("AddDecoration", "AddParticle", "AddText", "AddObject")
LEGACY_PAIR_TYPES = ("AddDecoration",)
GENERATED_UID_PATTERN = re.compile(r"^[0-9a-f]{32}$")
_MISSING = object()


class StorageData:
    """Mirror of PEV.Storage.EventInstanceData persisted fields."""

    def __init__(self):
        self.id = None
        self.version = None
        self.uid = ""
        self.package_id = None
        self.raw = {}
        self.extra = {}
        self.non_object_payload = _MISSING
        self.unparsed_payload = None
        self.original_body = None
        self.is_placeholder = False
        self.raw_carrier_token = None
        self.decoration_image = None


class DuplicateKeyError(ValueError):
    pass


def _unique_object(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise DuplicateKeyError("duplicate property: " + key)
        result[key] = value
    return result


def _reject_constant(token):
    raise ValueError("invalid JSON constant: " + token)


def _skip_ws(text, pos):
    while pos < len(text) and text[pos] in " \t\r\n":
        pos += 1
    return pos


def _ordinal_key(value):
    return value.encode("utf-16-be")


def _is_control(ch):
    code = ord(ch)
    return code < 32 or 127 <= code <= 159


def is_valid_package_id(value):
    if not isinstance(value, str) or not value.strip():
        return False
    if value in (".", "..") or ".." in value:
        return False
    for ch in value:
        if _is_control(ch) or ch.isspace() or ch in '/\\:*?"<>|':
            return False
    return True


def _text_field(obj, name, fallback=None):
    if name not in obj:
        return fallback
    value = obj[name]
    if not isinstance(value, str) or not value.strip():
        raise ValueError(f"invalid {name}")
    return value


def parse_body(text):
    """Mirror EventInstanceData.ParseBody. Returns (StorageData | None, error | None)."""
    if not isinstance(text, str) or not text.strip():
        return None, "empty payload"
    try:
        decoder = json.JSONDecoder(object_pairs_hook=_unique_object, parse_constant=_reject_constant)
        start = _skip_ws(text, 0)
        obj, end = decoder.raw_decode(text, start)
        if not isinstance(obj, dict):
            raise ValueError("event payload must be an object")
        if text[end:].strip():
            raise ValueError("unexpected content after the event payload")
        event_id = _text_field(obj, "id")
        if event_id is None or any(ch.isspace() or _is_control(ch) or ch in "/\\:" for ch in event_id):
            raise ValueError("missing or invalid id")
        if "s" in obj:
            schema = obj["s"]
            if type(schema) is not int or schema != 2:
                raise ValueError("unsupported event schema")
        package_id = _text_field(obj, "pkg")
        if package_id is not None and not is_valid_package_id(package_id):
            raise ValueError("invalid pkg")
        if "uid" not in obj and "p" not in obj:
            raise ValueError("missing uid and parameters")
        data = StorageData()
        data.id = event_id
        data.package_id = package_id
        data.version = _text_field(obj, "v", DEFAULT_VERSION)
        data.uid = _text_field(obj, "uid", "")
        data.original_body = text
        for key, value in obj.items():
            if key in ("id", "pkg", "v", "uid"):
                continue
            if key == "p":
                if isinstance(value, dict):
                    data.raw = dict(value)
                else:
                    data.non_object_payload = value
            else:
                data.extra[key] = value
        return data, None
    except Exception as exc:
        return None, str(exc)


def encode_base64url(text):
    encoded = base64.b64encode((text or "").encode("utf-8")).decode("ascii")
    return encoded.replace("+", "-").replace("/", "_").rstrip("=")


def try_decode_base64url(text):
    """Mirror DecorationCarrier.TryDecodeBase64Url."""
    if not isinstance(text, str) or not text:
        return None, "empty pev3 payload"
    for ch in text:
        if not (("A" <= ch <= "Z") or ("a" <= ch <= "z") or ("0" <= ch <= "9") or ch in "-_"):
            return None, "invalid base64url character"
    padded = text.replace("-", "+").replace("_", "/")
    remainder = len(padded) % 4
    if remainder == 0:
        pass
    elif remainder == 2:
        padded += "=="
    elif remainder == 3:
        padded += "="
    else:
        return None, "invalid base64url length"
    try:
        raw = base64.b64decode(padded, validate=True)
        return raw.decode("utf-8", errors="strict"), None
    except Exception as exc:
        return None, "base64url decode failed: " + str(exc)


def _dump_json(value):
    return json.dumps(value, ensure_ascii=False, separators=(",", ":"))


def to_payload(data):
    """Mirror EventInstanceData.ToPayload (canonical field order and sorted bodies)."""
    if data.original_body is not None:
        return data.original_body
    obj = {}
    obj["id"] = data.id or ""
    obj["v"] = data.version or DEFAULT_VERSION
    obj["uid"] = data.uid or ""
    if data.package_id:
        obj["pkg"] = data.package_id
    if data.non_object_payload is not _MISSING and not data.raw:
        obj["p"] = data.non_object_payload
    else:
        obj["p"] = {key: data.raw[key] for key in sorted(data.raw, key=_ordinal_key)}
    for key in sorted(data.extra, key=_ordinal_key):
        if key not in obj:
            obj[key] = data.extra[key]
    return _dump_json(obj)


def to_comment(data):
    if data.unparsed_payload is not None:
        return data.unparsed_payload
    return COMMENT_PREFIX + to_payload(data)


def pack_data(data):
    return PEV3_PREFIX + encode_base64url(to_payload(data))


def escape_comment(text):
    if text is not None and text.startswith(COMMENT_PREFIX):
        return "\\" + text
    return text


def is_pev_comment(comment):
    """Mirror EventInstanceData.IsPevComment (reserved envelope, not prose)."""
    if not isinstance(comment, str) or not comment.startswith(COMMENT_PREFIX):
        return False
    text = comment[len(COMMENT_PREFIX):]
    decoder = json.JSONDecoder()
    pos = _skip_ws(text, 0)
    if pos >= len(text) or text[pos] != "{":
        return False
    pos += 1
    has_id = False
    has_envelope = False
    while True:
        pos = _skip_ws(text, pos)
        if pos >= len(text):
            return has_id or has_envelope
        if text[pos] == "}":
            return False
        if text[pos] != '"':
            return has_id or has_envelope
        try:
            key, pos = decoder.raw_decode(text, pos)
        except Exception:
            return has_id or has_envelope
        if not isinstance(key, str):
            return has_id or has_envelope
        if key == "id":
            has_id = True
        elif key in ("uid", "pkg", "p", "v", "s"):
            has_envelope = True
        if has_id and has_envelope:
            return True
        pos = _skip_ws(text, pos)
        if pos >= len(text) or text[pos] != ":":
            return has_id or has_envelope
        pos += 1
        pos = _skip_ws(text, pos)
        try:
            _value, pos = decoder.raw_decode(text, pos)
        except Exception:
            return has_id or has_envelope
        pos = _skip_ws(text, pos)
        if pos >= len(text):
            return has_id or has_envelope
        if text[pos] == ",":
            pos += 1
            continue
        if text[pos] == "}":
            return False
        return has_id or has_envelope


def strip_trailing_protocol_tokens(text):
    current = text or ""
    while True:
        trimmed = current.rstrip(" ")
        sep = trimmed.rfind(" ")
        token = trimmed[sep + 1:] if sep >= 0 else trimmed
        if not token.startswith(PEV3_PREFIX):
            return current.rstrip(" ")
        current = trimmed[:sep] if sep >= 0 else ""


def _split_tag(raw_tag):
    """Mirror DecorationCarrier.TrySplitTag; returns (is_carrier, user_tag, data, error, token)."""
    raw = raw_tag or ""
    trimmed = raw.rstrip(" ")
    sep = trimmed.rfind(" ")
    token = trimmed[sep + 1:] if sep >= 0 else trimmed
    if not token.startswith(PEV3_PREFIX):
        return False, raw, None, None, None
    user_tag = strip_trailing_protocol_tokens(trimmed[:sep] if sep >= 0 else "")
    json_text, error = try_decode_base64url(token[len(PEV3_PREFIX):])
    data = None
    if json_text is not None:
        data, error = parse_body(json_text)
    if data is None:
        data = StorageData()
        data.unparsed_payload = token
        data.raw_carrier_token = token
        data.is_placeholder = True
    else:
        data.raw_carrier_token = token
    return True, user_tag, data, error, token


def strip_tag_payload(raw_tag):
    is_carrier, user_tag, _data, _error, _token = _split_tag(raw_tag)
    return user_tag if is_carrier else (raw_tag or "")


def compose_serialized_tag(user_tag, token):
    user = (user_tag or "").rstrip(" ")
    return token if not user else user + " " + token


def serialized_tag(user_tag, data):
    if data.is_placeholder and data.raw_carrier_token is not None:
        token = data.raw_carrier_token
    else:
        token = pack_data(data)
    return compose_serialized_tag(user_tag, token)


def _is_legacy_marker(image):
    return isinstance(image, str) and bool(image) and image.startswith(MARKER_PREFIX)


def read_legacy(decoration_image, masking_target):
    """Mirror DecorationCarrier.ReadLegacy; returns (data | None, error | None)."""
    if not _is_legacy_marker(decoration_image) or not isinstance(masking_target, str) or not masking_target.startswith(PEV2_PREFIX):
        return None, None
    body = masking_target[len(PEV2_PREFIX):]
    data, error = parse_body(body)
    if data is None:
        data = StorageData()
        data.original_body = body
        data.unparsed_payload = masking_target
        data.is_placeholder = True
    elif decoration_image != MARKER_PREFIX + (data.id or ""):
        error = f"decoration marker '{decoration_image}' does not match '{data.id}'"
        data.is_placeholder = True
    data.decoration_image = decoration_image
    return data, error


def read_fields(event_type_name, tag, decoration_image, masking_target):
    """Mirror DecorationCarrier.ReadFields / TryRead precedence (v3 tag wins over legacy pair)."""
    if event_type_name not in CARRIER_TYPES:
        return None, None
    is_carrier, _user_tag, data, error, _token = _split_tag(tag)
    if is_carrier:
        return data, error
    if event_type_name not in LEGACY_PAIR_TYPES:
        return None, None
    return read_legacy(decoration_image, masking_target)


def ensure_unique_identities(rows, new_uid):
    """Mirror LevelStorage.EnsureUniqueIdentities over flattened action+decoration rows.

    Non-copy rows are scanned first in order, then pending copies. Blank UIDs are
    treated as already-allocated fresh identities (Attach/PrepareImport allocates
    them with StableId.NewUid before the uniqueness pass).
    """
    used = set()
    pending = []
    output = [None] * len(rows)

    def reserve(candidate):
        uid = candidate
        while not uid or uid in used:
            uid = new_uid()
        used.add(uid)
        return uid

    for index, row in enumerate(rows):
        if row.get("pendingCopy"):
            pending.append(index)
            continue
        uid = row.get("uid") or ""
        if not uid or uid in used:
            uid = reserve(None)
        else:
            used.add(uid)
        output[index] = uid
    for index in pending:
        row = rows[index]
        candidate = row.get("uid") if row.get("hasCopyUid") else None
        output[index] = reserve(candidate)
    return output


def core_parity_errors(baseline):
    errors = []
    constants = baseline["constants"]

    def require(condition, message):
        if not condition:
            errors.append("core parity: " + message)

    require(constants["actionCommentPrefix"] == COMMENT_PREFIX, "checker COMMENT_PREFIX != baseline actionCommentPrefix")
    require(constants["pev3Prefix"] == PEV3_PREFIX, "checker PEV3_PREFIX != baseline pev3Prefix")
    require(constants["pev2Prefix"] == PEV2_PREFIX, "checker PEV2_PREFIX != baseline pev2Prefix")
    require(constants["legacyMarkerPrefix"] == MARKER_PREFIX, "checker MARKER_PREFIX != baseline legacyMarkerPrefix")
    require(constants["defaultDecorationTag"] == "", "baseline defaultDecorationTag must be empty")
    require(constants["defaultVersion"] == DEFAULT_VERSION, "checker DEFAULT_VERSION != baseline defaultVersion")
    require(tuple(constants["carrierTypes"]) == CARRIER_TYPES, "checker CARRIER_TYPES != baseline carrierTypes")
    require(tuple(constants["legacyPairCarrierTypes"]) == LEGACY_PAIR_TYPES,
            "checker LEGACY_PAIR_TYPES != baseline legacyPairCarrierTypes")
    require(constants["generatedUidPattern"] == GENERATED_UID_PATTERN.pattern,
            "checker generated UID pattern != baseline generatedUidPattern")

    event_src = EVENT_DATA_CS.read_text(encoding="utf-8-sig")
    carrier_src = CARRIER_CS.read_text(encoding="utf-8-sig")
    stable_src = STABLE_ID_CS.read_text(encoding="utf-8-sig")
    storage_src = LEVEL_STORAGE_CS.read_text(encoding="utf-8-sig")

    require(f'CommentPrefix = "{COMMENT_PREFIX}"' in event_src,
            "EventInstanceData.CommentPrefix changed")
    require(re.search(r"MaxDepth\s*=\s*64", event_src) is not None and constants["jsonMaxDepth"] == 64,
            "EventInstanceData JSON MaxDepth != 64")
    require("DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error" in event_src,
            "EventInstanceData no longer rejects duplicate JSON properties")
    require("DateParseHandling = DateParseHandling.None" in event_src,
            "EventInstanceData no longer preserves date-like strings")
    require('obj["uid"] = newUid ?? ""' in event_src,
            "PatchUidInRawJson uid update changed")

    require(f'DefaultTag = "{constants["defaultDecorationTag"]}"' in carrier_src,
            "DecorationCarrier.DefaultTag changed")
    require(f'PayloadPrefix = "{PEV3_PREFIX}"' in carrier_src,
            "DecorationCarrier.PayloadPrefix changed")
    require(f'LegacyPayloadPrefix = "{PEV2_PREFIX}"' in carrier_src,
            "DecorationCarrier.LegacyPayloadPrefix changed")
    require(f'MarkerPrefix = "{MARKER_PREFIX}"' in carrier_src,
            "DecorationCarrier.MarkerPrefix changed")
    require("StrictUtf8 = new UTF8Encoding(false, true)" in carrier_src,
            "DecorationCarrier no longer uses strict UTF-8")
    require(".Replace('+', '-').Replace('/', '_').TrimEnd('=')" in carrier_src,
            "DecorationCarrier.EncodeBase64Url alphabet/padding changed")
    carrier_match = re.search(r"IsCarrierType\(LevelEventType type\)\s*=>(.*?);", carrier_src, re.S)
    carrier_names = re.findall(r"LevelEventType\.(\w+)", carrier_match.group(1)) if carrier_match else []
    require([name for name in carrier_names if name in CARRIER_TYPES] == list(CARRIER_TYPES),
            "DecorationCarrier.IsCarrierType families != constants.carrierTypes")
    require('string.Equals(eventTypeName, "AddDecoration", StringComparison.Ordinal)' in carrier_src and
            "ev.eventType != LevelEventType.AddDecoration" in carrier_src,
            "legacy pev2 pair is no longer AddDecoration-only")
    require("TrimEnd(' ')" in carrier_src and "LastIndexOf(' ')" in carrier_src,
            "DecorationCarrier tag token delimiter changed")
    require("k.StartsWith(PayloadPrefix" in carrier_src or "StartsWith(PayloadPrefix" in carrier_src,
            "DecorationCarrier tag token prefix check changed")

    require('Guid.NewGuid().ToString("N")' in stable_src, "StableId.NewUid no longer Guid N")
    require(re.search(r"public static string NewUid\(\)\s*\{\s*return Guid\.NewGuid\(\)\.ToString\(\"N\"\);\s*\}", stable_src) is not None,
            "StableId.NewUid body changed")
    require("Scan(level.levelEvents, false);" in storage_src and "Scan(level.decorations, true);" in storage_src,
            "EnsureUniqueIdentities no longer scans actions before decorations")
    require("HasCopyUid ? data.Uid : null" in storage_src,
            "EnsureUniqueIdentities pending-copy UID policy changed")
    require("while (string.IsNullOrEmpty(uid) || !used.Add(uid)) uid = StableId.NewUid();" in storage_src,
            "EnsureUniqueIdentities fresh-UID reserve loop changed")
    require('HasCopyUid = true' in storage_src, "pending copy UID marker changed")
    return errors


def _build_data(spec):
    data = StorageData()
    data.id = spec.get("id")
    data.version = spec.get("version", DEFAULT_VERSION)
    data.uid = spec.get("uid", "")
    data.package_id = spec.get("packageId")
    data.raw = copy.deepcopy(spec.get("raw", {}))
    data.extra = copy.deepcopy(spec.get("extra", {}))
    if "nonObjectPayload" in spec:
        data.non_object_payload = copy.deepcopy(spec["nonObjectPayload"])
    if "originalBody" in spec:
        data.original_body = spec["originalBody"]
    return data


def verify_vectors(baseline):
    errors = []
    vectors = baseline["vectors"]

    # ---- @PEV2 action envelope ----
    envelope = vectors["actionEnvelope"]
    for case in envelope["canonicalVectors"]:
        label = "actionEnvelope/canonical/" + case["name"]
        data = _build_data(case["data"])
        if "originalBody" in case:
            data.original_body = case["originalBody"]
        actual_payload = to_payload(data)
        actual_comment = to_comment(data)
        if actual_payload != case["expectedPayload"]:
            errors.append(f"{label}: payload {actual_payload!r} != {case['expectedPayload']!r}")
        if actual_comment != case["expectedComment"]:
            errors.append(f"{label}: comment {actual_comment!r} != {case['expectedComment']!r}")
    for case in envelope["parseVectors"]:
        label = "actionEnvelope/parse/" + case["name"]
        data, error = parse_body(case["json"])
        if case["accepted"]:
            if data is None:
                errors.append(f"{label}: valid payload rejected: {error}")
                continue
            if error is not None:
                errors.append(f"{label}: unexpected error {error}")
            attr_names = {"originalBody": "original_body", "nonObjectPayload": "non_object_payload",
                          "packageId": "package_id"}
            for key, expected in case.get("expect", {}).items():
                actual = getattr(data, attr_names.get(key, key))
                if actual != expected:
                    errors.append(f"{label}: {key} {actual!r} != {expected!r}")
            if "expectedComment" in case and to_comment(data) != case["expectedComment"]:
                errors.append(f"{label}: comment {to_comment(data)!r} != {case['expectedComment']!r}")
            if "expectedSerializedComment" in case and escape_comment(to_comment(data)) != case["expectedSerializedComment"]:
                errors.append(f"{label}: escaped comment mismatch")
        else:
            if data is not None or not error:
                errors.append(f"{label}: invalid payload accepted")
            elif "errorContains" in case and case["errorContains"] not in error:
                errors.append(f"{label}: error {error!r} does not mention {case['errorContains']!r}")
    for case in envelope["commentRecognition"]:
        label = "actionEnvelope/recognition/" + case["name"]
        actual = is_pev_comment(case["comment"])
        if actual is not case["isEvent"]:
            errors.append(f"{label}: is_pev_comment {actual!r} != {case['isEvent']!r}")
    for case in envelope["escapeVectors"]:
        label = "actionEnvelope/escape/" + case["name"]
        actual = escape_comment(case["text"])
        if actual != case["escaped"]:
            errors.append(f"{label}: {actual!r} != {case['escaped']!r}")

    # ---- base64url ----
    for case in vectors["base64url"]["valid"]:
        label = "base64url/valid/" + case["name"]
        encoded = encode_base64url(case["json"])
        if encoded != case["encoded"]:
            errors.append(f"{label}: {encoded!r} != {case['encoded']!r}")
        decoded, error = try_decode_base64url(case["encoded"])
        if error is not None or decoded != case["json"]:
            errors.append(f"{label}: decode {decoded!r}/{error!r} != {case['json']!r}")
    for case in vectors["base64url"]["invalid"]:
        label = "base64url/invalid/" + case["name"]
        decoded, error = try_decode_base64url(case["input"])
        if decoded is not None or not error:
            errors.append(f"{label}: invalid input accepted")
        elif case.get("errorContains") and case["errorContains"] not in error:
            errors.append(f"{label}: error {error!r} does not mention {case['errorContains']!r}")
        elif len(case["input"]) % 4 == 1 and error != "invalid base64url length":
            errors.append(f"{label}: length-1 mod 4 must fail with invalid base64url length, got {error!r}")

    # ---- pev3 tag rules ----
    for case in vectors["pev3Tag"]:
        label = "pev3Tag/" + case["name"]
        is_carrier, user_tag, data, error, token = _split_tag(case["rawTag"])
        if is_carrier is not case["isCarrier"]:
            errors.append(f"{label}: isCarrier {is_carrier!r} != {case['isCarrier']!r}")
        if user_tag != case["userTag"]:
            errors.append(f"{label}: userTag {user_tag!r} != {case['userTag']!r}")
        if strip_tag_payload(case["rawTag"]) != case["strippedTag"]:
            errors.append(f"{label}: strippedTag {strip_tag_payload(case['rawTag'])!r} != {case['strippedTag']!r}")
        if not is_carrier:
            continue
        if token != case["token"]:
            errors.append(f"{label}: token {token!r} != {case['token']!r}")
        if data.is_placeholder is not case["placeholder"]:
            errors.append(f"{label}: placeholder {data.is_placeholder!r} != {case['placeholder']!r}")
        if bool(error) is not case["hasError"]:
            errors.append(f"{label}: hasError {bool(error)!r} != {case['hasError']!r}")
        if "payloadId" in case and data.id != case["payloadId"]:
            errors.append(f"{label}: payloadId {data.id!r} != {case['payloadId']!r}")
        if "payloadUid" in case and data.uid != case["payloadUid"]:
            errors.append(f"{label}: payloadUid {data.uid!r} != {case['payloadUid']!r}")
        actual_serialized = serialized_tag(user_tag, data)
        if actual_serialized != case["serializedTag"]:
            errors.append(f"{label}: serializedTag {actual_serialized!r} != {case['serializedTag']!r}")

    # ---- legacy pev2:/pev/<id> pair ----
    for case in vectors["legacyPair"]:
        label = "legacyPair/" + case["name"]
        data, error = read_fields(case["eventType"], case.get("tag", ""), case.get("decorationImage", ""),
                                  case.get("maskingTarget", ""))
        recognized = data is not None
        if recognized is not case["recognized"]:
            errors.append(f"{label}: recognized {recognized!r} != {case['recognized']!r}")
            continue
        if not recognized:
            continue
        if data.is_placeholder is not case["placeholder"]:
            errors.append(f"{label}: placeholder {data.is_placeholder!r} != {case['placeholder']!r}")
        if bool(error) is not case["hasError"]:
            errors.append(f"{label}: hasError {bool(error)!r} != {case['hasError']!r}")
        if "errorContains" in case and (not error or case["errorContains"] not in error):
            errors.append(f"{label}: error {error!r} does not mention {case['errorContains']!r}")
        if "payloadId" in case and data.id != case["payloadId"]:
            errors.append(f"{label}: payloadId {data.id!r} != {case['payloadId']!r}")
        if "payloadUid" in case and data.uid != case["payloadUid"]:
            errors.append(f"{label}: payloadUid {data.uid!r} != {case['payloadUid']!r}")
        if "migratedEncodedTag" in case:
            user_tag = strip_tag_payload(case.get("tag", ""))
            actual_tag = serialized_tag(user_tag, data)
            if actual_tag != case["migratedEncodedTag"]:
                errors.append(f"{label}: migratedEncodedTag {actual_tag!r} != {case['migratedEncodedTag']!r}")
        if "legacyFieldsCleared" in case:
            # Runtime WriteCarrier clears the virtual marker/payload only for a valid pair
            # whose marker matches the payload id; a real image or placeholder is preserved.
            expected_clear = not data.is_placeholder and data.id is not None and \
                case.get("decorationImage") == MARKER_PREFIX + data.id
            if expected_clear is not case["legacyFieldsCleared"]:
                errors.append(f"{label}: legacyFieldsCleared {expected_clear!r} != {case['legacyFieldsCleared']!r}")

    # ---- UID rules ----
    for case in vectors["uid"]:
        label = "uid/" + case["name"]
        counter = [0]

        def new_uid():
            counter[0] += 1
            return f"{counter[0]:032x}"

        actual = ensure_unique_identities(case["rows"], new_uid)
        if len(actual) != len(case["expected"]):
            errors.append(f"{label}: output length mismatch")
            continue
        for index, (got, expected) in enumerate(zip(actual, case["expected"])):
            if expected == "<new>":
                if not GENERATED_UID_PATTERN.fullmatch(got or ""):
                    errors.append(f"{label}: row {index} expected generated 32-hex UID, got {got!r}")
            elif got != expected:
                errors.append(f"{label}: row {index} {got!r} != {expected!r}")
        if len(set(actual)) != len(actual):
            errors.append(f"{label}: duplicate UIDs remain: {actual}")
    return errors


def run_checks(baseline_path=BASELINE):
    baseline = json.loads(Path(baseline_path).read_text(encoding="utf-8"))
    errors = []
    errors.extend(core_parity_errors(baseline))
    errors.extend(verify_vectors(baseline))
    return errors


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--baseline", type=Path, default=BASELINE)
    args = parser.parse_args()
    try:
        errors = run_checks(args.baseline)
    except (OSError, ValueError, KeyError) as exc:
        print(f"storage contract check failed to run: {exc}", file=sys.stderr)
        return 1
    if errors:
        for error in errors:
            print("STORAGE CONTRACT: " + error, file=sys.stderr)
        return 1
    baseline = json.loads(args.baseline.read_text(encoding="utf-8"))
    vectors = baseline["vectors"]
    count = (len(vectors["actionEnvelope"]["canonicalVectors"]) + len(vectors["actionEnvelope"]["parseVectors"]) +
             len(vectors["actionEnvelope"]["commentRecognition"]) + len(vectors["actionEnvelope"]["escapeVectors"]) +
             len(vectors["base64url"]["valid"]) + len(vectors["base64url"]["invalid"]) +
             len(vectors["pev3Tag"]) + len(vectors["legacyPair"]) + len(vectors["uid"]))
    print(f"PEV storage contract OK ({count} golden vectors; @PEV2 envelope, pev3 base64url/tag, "
          f"pev2 legacy pair, UID rules; Core constants verified)")
    return 0


if __name__ == "__main__":
    sys.exit(main())

"""UAssetAPI JSON dump loading and normalization (export/import indices to object paths)."""
import json
import pathlib
import typing

from . import _edgraph as edgraph

SKIP_KEYS: typing.Final = frozenset({
    "$type",
    "PropertyGuid",
    "IsZero",
    "PropertyTagFlags",
    "PropertyTypeName",
    "PropertyTagExtensions",
    "SerialSize",
    "SerialOffset",
    "ScriptSerializationStartOffset",
    "ScriptSerializationEndOffset",
    "Extras",
    "ArrayIndex",
    "Offset",
    "ObjectGuid",
})
INDEX_KEYS: typing.Final = frozenset({
    "OuterIndex",
    "ClassIndex",
    "SuperIndex",
    "TemplateIndex",
    "Index",
})
OBJECT_PROPERTY_TYPES: typing.Final = (
    "ObjectPropertyData",
    "InterfacePropertyData",
)


class Asset:
    def __init__(self, path: pathlib.Path):
        self.data: typing.Final = json.loads(path.read_text(encoding="utf-8"))
        self.names: typing.Final[list[str]] = self.data["NameMap"]
        self.imports: typing.Final = self.data["Imports"]
        self.exports: typing.Final = self.data["Exports"]
        self._paths: dict[int, str] = {}
        self.by_path: typing.Final = {self.ref(i + 1): e for i, e in enumerate(self.exports)}

    def ref(self, idx: int) -> str:
        """Full object path for an FPackageIndex (positive: export, negative: import, 0: None)."""
        if idx == 0:
            return "None"
        if idx not in self._paths:
            entry = self.exports[idx - 1] if idx > 0 else self.imports[-idx - 1]
            outer = entry.get("OuterIndex", 0)
            self._paths[idx] = entry["ObjectName"] if outer == 0 else f"{self.ref(outer)}.{entry['ObjectName']}"
        return self._paths[idx]

    def cls(self, export: dict) -> str:
        return self.ref(export.get("ClassIndex", 0)).split(".")[-1]

    def norm(self, v: object) -> object:
        """Strip serialization noise and replace object indices with '@path' strings."""
        if isinstance(v, list):
            return [self.norm(x) for x in v]
        if not isinstance(v, dict):
            return v
        t = v.get("$type", "")
        if "RawStructPropertyData" in t and v.get("StructType") == "EdGraphPinType" and v.get("Value"):
            return {
                "Name": v.get("Name"),
                "Value": str(edgraph.pin_type_from_b64(v["Value"], self.names, self.ref)),
            }
        if "TextPropertyData" in t:
            return {
                "Name": v.get("Name"),
                "Value": v.get("CultureInvariantString") or v.get("Value"),
            }
        is_object = any(o in t for o in OBJECT_PROPERTY_TYPES)
        return {
            k: ("@" + self.ref(x)) if isinstance(x, int) and ((k == "Value" and is_object) or k in INDEX_KEYS) else self.norm(x)
            for k, x in v.items()
            if k not in SKIP_KEYS
        }

"""Blueprint model built from a UAssetAPI dump: graph nodes (keyed by NodeGuid), wires, variables, widgets."""
import json
import pathlib
import re
import typing

from . import _asset as asset
from . import _edgraph as edgraph

LOC_KEY: typing.Final = re.compile(r"^[0-9A-F]{32}$")
REF_GUID: typing.Final = re.compile(r",? ?(MemberGuid|GraphGuid|VarGuid)=\{\1=\{[0-9A-F-]{36}\}\}")
EMPTY_VALUES: typing.Final = frozenset({
    "None",
    "",
    "@None",
    "[]",
    "{00000000-0000-0000-0000-000000000000}",
    "False",
    "0",
})
LABEL_PROPS: typing.Final = (
    "FunctionReference",
    "VariableReference",
    "MacroGraphReference",
    "EventReference",
    "DelegateReference",
    "TargetType",
    "StructType",
    "Enum",
    "CustomFunctionName",
    "ComponentPropertyName",
    "DelegatePropertyName",
    "InputKey",
    "InputActionName",
    "InputAxisName",
    "NodeComment",
    "NodeWidth",
    "NodeHeight",
    "ProxyFactoryFunctionName",
)
GRAPH_LISTS: typing.Final = (
    "UbergraphPages",
    "FunctionGraphs",
    "MacroGraphs",
    "DelegateSignatureGraphs",
    "EventGraphs",
)


def same(x: object, y: object) -> bool:
    """Equal, or both bare localization keys (regenerated whenever text is duplicated: noise)."""
    return x == y or (isinstance(x, str) and isinstance(y, str) and bool(LOC_KEY.match(x)) and bool(LOC_KEY.match(y)))


def strip_guids(x: object) -> str:
    """Drop member/graph/var GUIDs and loc keys, which the editor rewrites on load."""
    return REF_GUID.sub("", re.sub(r"[0-9A-F]{32}", "", str(x)))


def flat(v: object) -> str:
    """Compact string for a normalized property value."""
    if isinstance(v, list):
        parts = (
            f"{x['Name']}={flat(x.get('Value', x.get('EnumValue')))}" if isinstance(x, dict) and "Name" in x else flat(x)
            for x in v
        )
        return "{" + ", ".join(p for p in parts if p.split("=", 1)[-1] not in EMPTY_VALUES) + "}"
    if isinstance(v, dict):
        if "Value" in v:
            return flat(v["Value"])
        if "EnumValue" in v:
            return str(v["EnumValue"])
        return json.dumps(v)[:120]
    return str(v)


class Node(typing.NamedTuple):
    key: str
    path: str
    cls: str
    graph: str
    props: dict[str, str]
    pins: list[edgraph.Pin]
    label: str

    @property
    def short(self) -> str:
        return self.path.rsplit(".", 1)[1]

    @property
    def pos(self) -> tuple[int, int]:
        return int(self.props.get("NodePosX", 0)), int(self.props.get("NodePosY", 0))

    def pin_defaults(self) -> dict[str, str]:
        """Literal values on unconnected input pins."""
        return {
            p.name: (p.default_object if p.default_object != "None" else p.default) or p.default_text
            for p in self.pins
            if p.direction == "in" and not p.links and (p.default or p.default_text or p.default_object != "None")
        }


class End(typing.NamedTuple):
    node: str
    pin: str


Edge: typing.TypeAlias = tuple[End, End]


def _member(props: dict[str, str], key: str) -> str:
    v = props.get(key, "")
    name = re.search(r"MemberName=([^,}]+)", v)
    parent = re.search(r"MemberParent=@([^,}]+)", v)
    nm = name.group(1) if name else "?"
    return f"{parent.group(1).split('.')[-1].split('/')[-1]}::{nm}" if parent else nm


def _last(props: dict[str, str], key: str) -> str:
    return props.get(key, "?").lstrip("@").split(".")[-1]


def label(cls: str, props: dict[str, str]) -> str:
    """Editor-style node title."""
    c = cls.replace("K2Node_", "")
    match c:
        case "CallFunction" | "CallArrayFunction" | "CallParentFunction" | "CommutativeAssociativeBinaryOperator":
            return f"{c} {_member(props, 'FunctionReference')}"
        case "VariableGet":
            return f"Get {_member(props, 'VariableReference')}"
        case "VariableSet":
            return f"Set {_member(props, 'VariableReference')}"
        case "MacroInstance":
            m = re.search(r"MacroGraph=@([^,}]+)", props.get("MacroGraphReference", ""))
            return "Macro " + (m.group(1).split(".")[-1] if m else "?")
        case "Event":
            return "Event " + _member(props, "EventReference")
        case "CustomEvent":
            return "CustomEvent " + props.get("CustomFunctionName", "?")
        case "ComponentBoundEvent":
            return f"BoundEvent {props.get('ComponentPropertyName')}.{props.get('DelegatePropertyName')}"
        case "DynamicCast" | "ClassDynamicCast":
            return "CastTo " + _last(props, "TargetType")
        case "FunctionEntry" | "FunctionResult":
            return f"{c} {_member(props, 'FunctionReference')}" if "FunctionReference" in props else c
        case "MakeStruct" | "BreakStruct" | "SetFieldsInStruct":
            return f"{c} {_last(props, 'StructType')}"
        case "SwitchEnum" | "GetNumEnumEntries" | "ForEachElementInEnum" | "EnumEquality" | "EnumInequality":
            return f"{c} {_last(props, 'Enum')}"
        case "CreateDelegate":
            return f"CreateDelegate {props.get('SelectedFunctionName', '?')}"
        case "AddDelegate" | "RemoveDelegate" | "CallDelegate" | "ClearDelegate" | "AssignDelegate":
            return f"{c} {_member(props, 'DelegateReference')}"
        case "AsyncAction" | "BaseAsyncTask":
            return f"{c} {props.get('ProxyFactoryFunctionName', '?')}"
        case "CreateWidget" | "SpawnActorFromClass" | "ConstructObjectFromClass" | "Self" | "Knot" | "IfThenElse" \
                | "ExecutionSequence" | "Select" | "MakeArray" | "FormatText":
            return c
    bits = [f"{k}={props[k]}" for k in LABEL_PROPS if props.get(k, "") not in ("", "None")]
    return REF_GUID.sub("", f"{c}({'; '.join(bits)})") if bits else c


class Blueprint:
    def __init__(self, path: pathlib.Path):
        self.asset: typing.Final = asset.Asset(path)
        a = self.asset
        raw = [
            (a.ref(i + 1), a.cls(e), e)
            for i, e in enumerate(a.exports)
            if a.cls(e).startswith(("K2Node", "EdGraphNode"))
        ]
        # Graph nodes live under the Blueprint object; the generated class (*_C) only holds compiled copies.
        raw = [(p, c, e) for p, c, e in raw if ".WidgetTree." not in p and not p.split(".")[0].endswith("_C")]
        nodes = [self._node(p, c, e) for p, c, e in raw]
        self.nodes: typing.Final[dict[str, Node]] = {n.key: n for n in nodes}
        path_key = {n.path: n.key for n in nodes}
        pin_names = {(n.path, p.id): p.name for n in nodes for p in n.pins}
        self.edges: typing.Final[set[Edge]] = {
            tuple(sorted((
                End(n.key, p.name),
                End(path_key.get(link.owner, link.owner), pin_names.get(link, f"?{link.guid[:8]}")),
            )))
            for n in nodes
            for p in n.pins
            for link in p.links
            if link
        }

    def _node(self, path: str, cls: str, export: dict) -> Node:
        a = self.asset
        props = {d["Name"]: flat(a.norm(d)) for d in export.get("Data") or [] if isinstance(d, dict)}
        pins, _ = edgraph.parse_pins(export["Extras"], a.names, a.ref) if export.get("Extras") else ([], 0)
        return Node(
            key=re.search(r"[0-9A-F-]{36}", props["NodeGuid"]).group(0),
            path=path,
            cls=cls,
            graph=path.rsplit(".", 1)[0],
            props=props,
            pins=pins,
            label=label(cls, props),
        )

    def _bp_props(self) -> dict[str, dict]:
        bp = next((e for e in self.asset.exports if self.asset.cls(e) in ("WidgetBlueprint", "Blueprint")), None)
        return {d["Name"]: d for d in bp.get("Data") or []} if bp else {}

    def variables(self) -> dict[str, str]:
        nv = self._bp_props().get("NewVariables")
        fields = [{x["Name"]: x for x in v["Value"]} for v in nv["Value"]] if nv else []
        return {
            f["VarName"]["Value"]: flat(self.asset.norm(f["VarType"]))
            + (f" default={f['DefaultValue']['Value']!r}" if f.get("DefaultValue", {}).get("Value") else "")
            for f in fields
        }

    def graphs(self) -> set[tuple[str, str]]:
        props = self._bp_props()
        return {
            (k, self.asset.norm(x)["Value"].lstrip("@"))
            for k in GRAPH_LISTS
            if k in props
            for x in props[k]["Value"]
        }

    def widgets(self) -> dict[str, tuple[str, dict[str, str]]]:
        a = self.asset
        return {
            p: (a.cls(e), {d["Name"]: flat(a.norm(d)) for d in e.get("Data") or [] if isinstance(d, dict)})
            for p, e in a.by_path.items()
            if (parts := p.split(".")) and len(parts) >= 3 and parts[1] == "WidgetTree" and not parts[0].endswith("_C")
        }

    def describe(self, end: End, mark: typing.Container[str] = ()) -> str:
        n = self.nodes.get(end.node)
        if not n:
            return f"<missing {end.node}>.{end.pin}"
        return f"{'NEW ' if end.node in mark else ''}[{n.short}] {n.label} :: {end.pin}"

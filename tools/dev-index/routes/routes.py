"""Read-only, bounded navigation over a pinned Git tree and a Roslyn index (Python stdlib)."""
from __future__ import annotations

import argparse
from collections import defaultdict
import json
from pathlib import Path
import re
import subprocess
import sys
from xml.parsers import expat

# Both standalone CLI and MCP use the same installed local-only Git policy.
sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "mcp"))
try:
    from index_store import local_git_environment
finally:
    del sys.path[0]

APP = "src/GmcSmeta.App/"
DOCS = ("docs/MASTER_TODO.md", "docs/S1_START.md", "docs/S1_REMAINING_STEPS_20261214.md",
        "docs/EXECUTION_TODO_20261128.md")
CONTEXT_DOCS = ("AGENTS.md", "docs/PROJECT_RULES.md", "docs/DEVTOOLS_TODO.md")
XNS = "http://schemas.microsoft.com/winfx/2006/xaml|"
EVENTS = frozenset(("Click SelectionChanged Checked Unchecked Loaded Unloaded Closed Closing "
                    "PreviewKeyDown PreviewKeyUp KeyDown KeyUp MouseDown MouseUp MouseDoubleClick "
                    "PreviewMouseDown PreviewMouseUp PreviewMouseLeftButtonDown PreviewMouseRightButtonDown "
                    "LostFocus GotFocus TextChanged CellEditEnding BeginningEdit PreparingCellForEdit RowEditEnding "
                    "CurrentCellChanged SelectedCellsChanged ContextMenuOpening Opened Executed CanExecute "
                    "PreviewExecuted PreviewCanExecute DragOver Drop PreviewDrop ValueChanged").split())
IDENT = re.compile(r"[^\W\d]\w*\Z", re.UNICODE)
ID = re.compile(r"(?:(?:[A-Z]{1,6}\d+|[A-Z]{2,}(?:-[A-Z]+)*-\d+)(?:\.\d+)*|[0-9]+(?:\.[0-9]+)+)\Z", re.I)
MAX_JSON = 24000                 # UTF-8 compact serialized response, not an estimated token count.
MAX_BLOB = 3 * 1024 * 1024
MAX_BATCH = 12 * 1024 * 1024
MAX_SITES = 30


def bounded_int(value, high):
    if isinstance(value, bool):
        raise ValueError("integer required")
    try:
        return min(high, max(1, int(value)))
    except (TypeError, ValueError):
        raise ValueError("integer required") from None


def clean_query(query):
    if not isinstance(query, str) or not query.strip() or len(query) > 160 or any(ord(c) < 32 for c in query):
        raise ValueError("query must be 1..160 printable characters")
    return query.strip()


def text_match(query):
    boundary = ID.fullmatch(query) is not None
    return re.compile((r"(?<!\w)" if boundary else "") + re.escape(query) + (r"(?!\w)" if boundary else ""), re.I)


def short(text, count=180):
    return text if len(text) <= count else text[:count - 1] + "…"


class Repo:
    """Use regular Git blobs ONLY. Never open a path taken from a TODO, XAML or index."""
    def __init__(self, path, index, *, verifiedRepoSha=None):
        self.root = Path(path).resolve(strict=True)
        self.sha = self.git("rev-parse", "--verify", "HEAD").decode("ascii").strip()
        top = Path(self.git("rev-parse", "--show-toplevel").decode().strip()).resolve(strict=True)
        if top != self.root:
            raise ValueError("repo must be the checkout root")
        sha_pattern = r"(?:[a-f0-9]{40}|[a-f0-9]{64})"
        self.indexed_sha = index.get("repoSha")
        if (not re.fullmatch(sha_pattern, self.sha) or not isinstance(self.indexed_sha, str)
                or not re.fullmatch(sha_pattern, self.indexed_sha)):
            raise ValueError("missing or invalid index repoSha")
        self.verified_sha = verifiedRepoSha
        if verifiedRepoSha is None:
            if self.indexed_sha != self.sha:
                raise ValueError("missing or stale index repoSha; rebuild for this HEAD")
        else:
            # INTERNAL bridge only: the existing IndexStore has already verified the full
            # source fingerprint, graph digest and same-worktree provenance with the engine.
            # A user CLI/MCP request never supplies this argument. Do not rewrite repoSha.
            provenance = index.get("provenance")
            if (not isinstance(verifiedRepoSha, str) or verifiedRepoSha != self.sha or
                    not isinstance(provenance, dict) or type(provenance.get("schemaVersion")) is not int or
                    provenance["schemaVersion"] != 1 or provenance.get("indexedAtSha") != self.indexed_sha or
                    any(not re.fullmatch(r"[a-f0-9]{64}", str(provenance.get(k, "")))
                        for k in ("graphKey","worktreeId")) or
                    not re.fullmatch(r"[a-f0-9]{64}", str(index.get("sourceFingerprint", "")))):
                raise ValueError("verified route HEAD or graph provenance mismatch")
            indexed_commit = self.git("rev-parse","--verify",self.indexed_sha+"^{commit}").decode("ascii").strip()
            if indexed_commit != self.indexed_sha:
                raise ValueError("indexed Git commit is not available in this repository")
        self.notes = []
        self.dirty = set(self.git("diff","--no-ext-diff","--no-textconv","--name-only","-z",self.sha,"--",APP).decode("utf-8","replace").split("\0"))

    def ensure_current_head(self):
        if self.git("rev-parse","--verify","HEAD").decode("ascii").strip() != self.sha:
            raise ValueError("HEAD changed during route query; retry on a stable checkout")

    def git(self, *args, data=None, allow_nomatch=False):
        result = subprocess.run(["git", "-c", "safe.directory=" + self.root.as_posix(), "-c", "core.quotepath=false",
                                 "-C", str(self.root), *args], input=data, stdin=subprocess.DEVNULL if data is None else None,
                                capture_output=True, timeout=15, check=False, env=local_git_environment())
        if result.returncode not in ((0, 1) if allow_nomatch else (0,)):
            raise ValueError("could not read pinned repository with git " + args[0])
        return result.stdout

    def blobs(self, requested, suffixes, max_files):
        # ls-tree returns only hashes, object sizes and relative names; -- does not permit revisions.
        if not requested:
            return []
        rows = self.git("ls-tree", "-zrl", "--full-tree", self.sha, "--", *requested)
        chosen, size = [], 0
        for row in rows.rstrip(b"\0").split(b"\0"):
            if not row:
                continue
            meta, name = row.split(b"\t", 1)
            mode, kind, oid, nbytes = meta.split()
            name = name.decode("utf-8", "replace")
            if mode not in (b"100644", b"100755") or kind != b"blob" or not name.endswith(suffixes):
                continue
            if name not in DOCS and name not in CONTEXT_DOCS and not name.startswith(APP):
                continue
            n = int(nbytes)
            if n > MAX_BLOB or size + n > MAX_BATCH or len(chosen) >= max_files:
                if "file coverage capped" not in self.notes:
                    self.notes.append("file coverage capped")
                continue
            chosen.append((name, oid, n))
            size += n
        if not chosen:
            return []
        output = self.git("cat-file", "--batch", data=b"\n".join(row[1] for row in chosen) + b"\n")
        result, offset = [], 0
        for name, oid, n in chosen:
            header_end = output.index(b"\n", offset)
            h = output[offset:header_end].split()
            if h != [oid, b"blob", str(n).encode("ascii")]:
                raise ValueError("invalid cat-file record")
            start = header_end + 1
            result.append((name, output[start:start+n]))
            offset = start + n + 1
        return result

    def source_hits(self, query, limit):
        # Git only returns matching filenames; use bounded pinned blobs for line numbers and Unicode matching.
        output = self.git("grep", "--no-textconv", "-IlziF", "-e", query, self.sha,
                          "--", ":(glob)" + APP + "**/*.cs", allow_nomatch=True)
        prefix = self.sha + ":"
        names = [entry.decode("utf-8", "replace") for entry in output.split(b"\0") if entry]
        files = [entry[len(prefix):] for entry in names if entry.startswith(prefix + APP)]
        if len(files) > limit:
            self.notes.append("source file results capped")
        hits, match = [], text_match(query)
        for file, data in self.blobs(files[:limit], (".cs",), limit):
            for line, value in enumerate(data.decode("utf-8-sig", "replace").splitlines(), 1):
                if match.search(value):
                    hits.append((file, line))
                    if len(hits) >= limit:
                        return hits
        return hits


PNS = "http://schemas.microsoft.com/winfx/2006/xaml/presentation|"
STATIC_RESOURCE = re.compile(r"\{StaticResource\s+([^\W\d]\w*)\}\Z", re.UNICODE)
ELEMENT_NAME = re.compile(r"\{Binding\s+ElementName\s*=\s*([^\W\d]\w*)\}\Z", re.UNICODE)
WINDOW = PNS + "Window"
ROOT_RESOURCES = PNS + "Window.Resources"
ROOT_COMMAND_BINDINGS = PNS + "Window.CommandBindings"
SCOPE_BARRIERS = {"Window", "UserControl", "Page", "Popup", "ContextMenu", "ResourceDictionary", "Style",
                  "Setter", "DataTemplate", "ControlTemplate", "ItemsPanelTemplate", "HierarchicalDataTemplate"}


# Explicit built-in controls only; no custom types, styles, or generated template inference.
INLINE_TEMPLATE_OWNERS = frozenset(("Button ToggleButton RepeatButton CheckBox RadioButton "
                                   "ContentControl Label TextBox PasswordBox ComboBox ComboBoxItem "
                                   "ListBox ListBoxItem ScrollViewer DataGrid DataGridCell DataGridRow "
                                   "TabControl TabItem Slider ProgressBar TreeView TreeViewItem").split())


class InlineTemplateParts:
    """Collect a lexical owner/part declaration, never an instantiated WPF namescope."""
    def __init__(self):
        self.frames, self.candidates = [], {}
        self.unsupported_names = False

    def start(self, tag, attrs, stack, line, column, site_id, root_class, in_root_markup, crosses_scope):
        element = tag.rsplit("|", 1)[-1]
        parent_owner, parent_property, parent_template, parent_root = (
            self.frames[-1] if self.frames else (None, None, None, True))
        owner = prop = template = None
        name_attrs = [attrs[k] for k in (XNS + "Name", "Name") if k in attrs]
        name = name_attrs[0] if len(name_attrs) == 1 and IDENT.fullmatch(name_attrs[0]) else None
        location = {"line": line, "column": column, "element": element}
        # Property-element names aren't counted by the literal-attribute index. Don't
        # assert uniqueness when they occur anywhere in the pinned document.
        if element.endswith(".Name") or tag == XNS + "Name":
            self.unsupported_names = True
        ordinary = (tag == PNS + element and "." not in element and (not stack or XNS + "Class" not in attrs)
                    and not any("NameScope" in k.rsplit("|", 1)[-1] for k in attrs)
                    and not any(k.startswith(XNS) and k not in (XNS + "Class", XNS + "Name", XNS + "Uid", XNS + "FieldModifier")
                                for k in attrs))
        root_path = parent_root and ordinary and (not stack or not crosses_scope(tag))

        if name and root_class and in_root_markup and root_path and element in INLINE_TEMPLATE_OWNERS:
            owner = {"location": dict(location, name=name), "properties": 0,
                     "attribute": any(k.rsplit("|", 1)[-1].rsplit(".", 1)[-1] == "Template" for k in attrs)}
        if parent_owner is not None and element.endswith(".Template"):
            parent_owner["properties"] += 1
            prop = {"owner": parent_owner, "children": 0, "eligible": tag == stack[-1] + ".Template" and not attrs}
        if parent_property is not None:
            parent_property["children"] += 1
            owner_location = parent_property["owner"]["location"]
            if (parent_property["eligible"] and tag == PNS + "ControlTemplate"
                    and attrs == {"TargetType": owner_location["element"]}):
                template = {"property": parent_property, "location": location, "roots": 0}
        elif parent_template is not None:
            if stack[-1] == PNS + "ControlTemplate":
                parent_template["roots"] += 1
        if parent_template is not None and ordinary and not crosses_scope(tag):
            # Do not cross property setters, nested templates/resources, custom XAML, or other scopes.
            template = parent_template
            if name and site_id is not None:
                self.candidates[site_id] = (template, dict(location, name=name))
        self.frames.append((owner, prop, template, root_path))

    def end(self):
        self.frames.pop()

    def unique(self, names):
        result = {}
        if self.unsupported_names:
            return result
        for site_id, (template, part) in self.candidates.items():
            prop = template["property"]
            owner = prop["owner"]
            loc = owner["location"]
            if (not owner["attribute"] and owner["properties"] == prop["children"] == template["roots"] == 1
                    and len(names[loc["name"]]) == len(names[part["name"]]) == 1):
                result[site_id] = {"owner": loc, "template": template["location"], "part": part}
        return result


def xaml_sites(data, *, inline_parts=None):
    """Pinned markup evidence only; never evaluate WPF objects, resources or bindings."""
    parser = expat.ParserCreate(namespace_separator="|")
    parser.SetParamEntityParsing(expat.XML_PARAM_ENTITY_PARSING_NEVER)
    def forbid(*_):
        raise ValueError("DTD or external entity rejected")
    parser.StartDoctypeDeclHandler = forbid
    parser.ExternalEntityRefHandler = forbid
    root_class, sites, stack = "", [], []
    root_tag = None
    keys, names, declarations, command_bindings = defaultdict(list), defaultdict(list), defaultdict(list), defaultdict(list)
    command_uses, element_uses = {}, defaultdict(list)
    unsupported_dictionary = False
    unknown_binding = False
    unsupported_target = False
    resource_blocks, binding_blocks = 0, 0
    template_parts = InlineTemplateParts() if inline_parts is not None else None

    def lname(tag):
        return tag.rsplit("|", 1)[-1]

    def crosses_scope(tag):
        name = lname(tag)
        return (name in SCOPE_BARRIERS or name.endswith((".Resources", ".Template", ".ContentTemplate", ".ItemTemplate"))
                or name.endswith("Template") or "NameScope" in name)

    def start(tag, attrs):
        nonlocal root_class, root_tag, unsupported_dictionary, unknown_binding, unsupported_target, resource_blocks, binding_blocks
        if not stack:
            root_class = attrs.get(XNS + "Class", "")
            root_tag = tag
        line, column = parser.CurrentLineNumber, parser.CurrentColumnNumber + 1
        element = lname(tag)
        if stack == [WINDOW]:
            if tag == ROOT_RESOURCES:
                resource_blocks += 1
            if tag == ROOT_COMMAND_BINDINGS:
                binding_blocks += 1
        if element.endswith(".CommandTarget"):
            unsupported_target = True
        # Scope cannot be inferred through a template, resource, popup or nested namescope.
        in_root_markup = not any(crosses_scope(parent) for parent in stack[1:]) and (not stack or not crosses_scope(tag))
        if (element == "ResourceDictionary" and "Source" in attrs) or element.endswith(".MergedDictionaries"):
            unsupported_dictionary = True
        key = attrs.get(XNS + "Key")
        if key and IDENT.fullmatch(key):
            keys[key].append((line, column))
            if tag in (PNS + "RoutedCommand", PNS + "RoutedUICommand") and stack == [WINDOW, ROOT_RESOURCES] and set(attrs) == {XNS + "Key"}:
                declarations[key].append({"line": line, "column": column, "element": element})
        # Same literal name in any nested scope is deliberately ambiguous for this narrow join.
        literal_names = {attrs[k] for k in (XNS + "Name", "Name") if k in attrs and IDENT.fullmatch(attrs[k])}
        for name in literal_names:
            names[name].append({"line": line, "column": column, "element": element,
                                "eligible": in_root_markup and len(literal_names) == 1})
        labels = {a: short(attrs[a]) for a in ("Header", "Content", "Name", "Title", "ToolTip", "AutomationProperties.Name") if a in attrs}
        if XNS + "Name" in attrs:
            labels["Name"] = short(attrs[XNS + "Name"])
        bindings = {}
        for attr, value in attrs.items():
            if "|" in attr:  # no design-time/XML extension attribute is a runtime event
                continue
            event = attr.rsplit(".", 1)[-1]
            if event in EVENTS or event == "Command":
                bindings[event] = short(value, 360)
        if element == "EventSetter" and attrs.get("Handler"):
            bindings["EventSetter." + attrs.get("Event", "?")] = attrs["Handler"]
        literal_command = STATIC_RESOURCE.fullmatch(attrs.get("Command", "").strip())
        if tag == PNS + "CommandBinding":
            if literal_command:
                command_bindings[literal_command[1]].append({
                    "line": line, "column": column, "executed": attrs.get("Executed", ""), "canExecute": attrs.get("CanExecute", ""),
                    "eligible": stack == [WINDOW, ROOT_COMMAND_BINDINGS] and set(attrs) == {"Command", "Executed", "CanExecute"}
                    and bool(IDENT.fullmatch(attrs.get("Executed", ""))) and bool(IDENT.fullmatch(attrs.get("CanExecute", "")))})
            else:
                unknown_binding = True
        simple_elements = []
        for attr, value in attrs.items():
            if "|" not in attr and IDENT.fullmatch(attr):
                match = ELEMENT_NAME.fullmatch(value.strip())
                if match:
                    simple_elements.append({"attribute": attr, "value": short(value, 360), "name": match[1]})
        site_id = None
        if labels or bindings or simple_elements:
            site_id = len(sites)
            sites.append((line, element, labels, bindings))
            if literal_command and tag in (PNS + "Button", PNS + "MenuItem"):
                command_uses[site_id] = (literal_command[1], column,
                                         in_root_markup and not any(k.rsplit(".", 1)[-1] == "CommandTarget" for k in attrs))
            for link in simple_elements:
                element_uses[site_id].append(dict(link, column=column, eligible=in_root_markup))
        if template_parts is not None:
            template_parts.start(tag, attrs, stack, line, column, site_id, root_class, in_root_markup, crosses_scope)
        stack.append(tag)

    def end(tag):
        if not stack or stack[-1] != tag:
            raise ValueError("invalid XAML stack")
        stack.pop()
        if template_parts is not None:
            template_parts.end()
    parser.StartElementHandler, parser.EndElementHandler = start, end
    parser.Parse(data, True)
    commands, element_links = {}, {}
    for site_id, (key, column, eligible) in command_uses.items():
        resource, binding = declarations[key], command_bindings[key]
        if (root_tag == WINDOW and root_class and eligible and not unsupported_dictionary and not unknown_binding and not unsupported_target and resource_blocks == binding_blocks == 1
                and len(keys[key]) == len(resource) == len(binding) == 1 and binding[0]["eligible"]):
            commands[site_id] = {"key": key, "useColumn": column, "resource": resource[0], "binding": binding[0]}
    for site_id, links in element_uses.items():
        result = []
        for link in links:
            targets = names[link["name"]]
            info = {k: v for k, v in link.items() if k != "eligible"}
            if root_class and link["eligible"] and len(targets) == 1 and targets[0]["eligible"]:
                info["target"] = {k: v for k, v in targets[0].items() if k != "eligible"}
            result.append(info)
        element_links[site_id] = result
    if template_parts is not None:
        inline_parts.update(template_parts.unique(names))
    return root_class, sites, commands, element_links

def symbol_summary(d):
    return {k:d[k] for k in ("id", "name", "kind", "container", "file", "line") if k in d}


def sql_symbol(d):
    """This classifies named *code* entry points, never a runtime SQL query, lock, or transaction."""
    kind = str(d.get("container", "")).removeprefix("global::")
    assembly = str(d.get("assembly", ""))
    cls = kind.rsplit(".", 1)[-1]
    if kind.startswith(("Microsoft.Data.SqlClient.", "System.Data.SqlClient.")):
        return "SQL client API symbol"
    if (assembly == "GmcSmeta.Core" or kind.startswith("GmcSmeta.Core.")) and cls.startswith("Sql"):
        return "core SQL-named type (not runtime evidence)"
    return None


class Graph:
    def __init__(self, index):
        self.ids, self.names, self.handlers = {}, defaultdict(list), defaultdict(dict)
        # Roslyn assembly identity is NOT the XAML namespace (the App is named GMC-Smeta-Next).
        # Establish exactly one WPF assembly using project diagnostics and App declaration paths.
        definitions = index.get("definitions", ())
        candidates = {d.get("assembly") for d in definitions
                      if d.get("assembly") and str(d.get("file","")).startswith(APP)}
        projects = index.get("diagnostics", {}).get("projects", ())
        if projects:
            wpf = {p.get("assembly") for p in projects if "-windows" in str(p.get("tfm",""))}
            candidates &= wpf
        self.app_assembly = next(iter(candidates)) if len(candidates) == 1 else None
        for d in definitions:
            if not d.get("id") or not d.get("name"):
                continue
            self.ids.setdefault(d["id"], d)
            self.names[d["name"].casefold()].append(d)
            if (str(d.get("kind", "")).casefold() == "method" and self.app_assembly is not None and d.get("assembly") == self.app_assembly
                    and str(d.get("file","")).startswith(APP)):
                self.handlers[(str(d.get("container", "")).removeprefix("global::"), d["name"])][d["id"]] = d
        self.calls = index.get("calls", ())
        self.refs = index.get("references", ())

    def path(self, roots, depth, limit):
        depth = max(0, min(3, int(depth)))
        allowed = {r for r in roots if r in self.ids}
        if not allowed or depth == 0:
            return [], False
        # Search beyond a busy UI handler before choosing the small output; preserve full ancestry
        # of reached SQL-named core symbols. This is static code evidence, not proof of execution.
        frontier, visited = allowed, set(allowed)
        pool, parents, sites, capped = [], {}, set(), False
        for level in range(1, depth+1):
            if not frontier:
                break
            nxt = set()
            for e in self.calls:
                u, v = e.get("callerId"), e.get("calleeId")
                if u not in frontier or v not in self.ids:
                    continue
                key = (u,v,e.get("file"),e.get("line"),e.get("column"))
                if key in sites:
                    continue
                if len(pool) >= 3000:
                    capped = True
                    break
                sites.add(key)
                entry = {k:e[k] for k in ("callerId","calleeId","file","line","kind") if k in e}
                entry.update(depth=level,evidence="semantic",target=self.ids[v]["name"])
                marker = sql_symbol(self.ids[v])
                if marker:
                    entry["targetClass"] = marker
                pool.append(entry)
                if v not in visited:
                    parents.setdefault(v, entry)
                    if len(nxt) < 400:
                        nxt.add(v)
                    else:
                        capped = True
            visited.update(nxt)
            frontier = nxt
        chosen, used = [], set()
        for leaf in [e for e in pool if "targetClass" in e] + pool:
            if len(chosen) >= limit:
                break
            chain = [leaf]
            while chain[-1]["callerId"] not in allowed:
                parent = parents.get(chain[-1]["callerId"])
                if parent is None or parent["depth"] >= chain[-1]["depth"]:
                    break
                chain.append(parent)
            extra = [e for e in reversed(chain) if id(e) not in used]
            if len(chosen) + len(extra) <= limit:
                chosen.extend(extra)
                used.update(id(e) for e in extra)
        return chosen, capped or len(chosen)<len(pool)


def fit(result, arrays):
    # Bound even very long Roslyn symbol IDs. Remove complete records, never corrupt an ID.
    result["truncated"] = bool(result.get("truncated"))
    def size():
        return len(json.dumps(result, ensure_ascii=False, separators=(",",":")).encode())
    while size() > MAX_JSON:
        # Keep some evidence of each kind; drop the heaviest tail.
        options = [k for k in arrays if result.get(k)]
        if not options:
            raise ValueError("fixed metadata exceeded result budget")
        key = max(options, key=lambda k: len(json.dumps(result[k], ensure_ascii=False)))
        result[key].pop()
        result["truncated"] = True
    return result


def doc_hits(repo, query, limit):
    pattern, results = text_match(query), []
    for path, data in repo.blobs(DOCS, (".md",), len(DOCS)):
        for ln, line in enumerate(data.decode("utf-8-sig", "replace").splitlines(), 1):
            m = pattern.search(line)
            if not m:
                continue
            # Preserve exact literal substring, centered on the match if the original line is long.
            start = max(0, min(m.start()-70, len(line)-350))
            end = min(len(line), start+350)
            rank = (0 if line.lstrip().startswith("#") else 1 if re.match(r"^\s*[-*]\s+\[[ xX]\]\s+\**" + re.escape(query) + r"(?!\w)", line, re.I) else 2)
            results.append((rank, {
                "file":path,"line":ln,"text":line[start:end],"partial":start>0 or end<len(line),"evidence":"todo text"}))
    results.sort(key=lambda pair:(pair[0], DOCS.index(pair[1]["file"]), pair[1]["line"]))
    return [v for _, v in results[:limit]], len(results) > limit


def run(repo_path, index, query, limit, depth, include_docs, *, verifiedRepoSha=None):
    query, limit = clean_query(query), bounded_int(limit, MAX_SITES)
    if not isinstance(index, dict):
        raise ValueError("parsed Roslyn index required")
    root, graph = Repo(repo_path, index, verifiedRepoSha=verifiedRepoSha), Graph(index)
    matcher = text_match(query)
    evidence_docs, clipped_docs = doc_hits(root, query, MAX_SITES) if include_docs else ([], False)
    docs = evidence_docs[:limit]
    clipped_docs |= len(evidence_docs) > limit
    by_task_id = include_docs and ID.fullmatch(query) is not None
    out = {"repoSha":root.sha, "indexedAtSha":root.indexed_sha, "query":query, "source":"HEAD blobs; semantic calls from index", "sites":[], "symbols":[], "calls":[],
           "notes":root.notes, "truncated":clipped_docs}
    if root.verified_sha is not None:
        out["verifiedRepoSha"] = root.verified_sha
    if include_docs:
        out["todo"] = docs
    starts = set()
    for path, data in root.blobs([APP.rstrip("/")], (".xaml",), 256):
        try:
            inline_parts = {}
            cls, sites, commands, element_links = xaml_sites(data, inline_parts=inline_parts)
        except (expat.ExpatError, ValueError):
            if len(root.notes) < 8:
                root.notes.append("XAML not parsed: " + path)
            continue
        for site_id, (line, tag, labels, bindings) in enumerate(sites):
            local_links = element_links.get(site_id, ())
            inline_part = inline_parts.get(site_id)
            corpus = "\n".join([tag, *labels.values(), *bindings.values(), *(link["value"] for link in local_links)])
            task_line = None
            if not matcher.search(corpus):
                if not by_task_id:
                    continue
                # A shared multi-word label narrows the search; it does not prove a task owns this command.
                for attr in ("Content", "Header", "Title"):
                    label = labels.get(attr, "").strip(" …._").casefold()
                    if label.startswith("{") or len(label)<10 or len(label.split())<3:
                        continue
                    task_line = next((d for d in evidence_docs if label in d["text"].casefold()),None)
                    if task_line:
                        break
                if not task_line:
                    continue
            if len(out["sites"]) >= limit:
                out["truncated"] = True
                break
            site = {"file":path,"line":line,"element":tag,"labels":labels,"class":cls,
                    "evidence":"xaml syntax","bindings":[]}
            if path in root.dirty:
                site["markupState"] = "pinned HEAD markup; worktree differs"
            if task_line:
                site["candidateEvidence"] = "heuristic: same label occurs in TODO; task ownership not verified"
                site["fromTodo"] = {k:task_line[k] for k in ("file","line")}
            if local_links:
                markup = []
                for link in local_links:
                    info = {k: v for k, v in link.items() if k != "target"}
                    info.update(status="unresolved", evidence="literal XAML ElementName", runtimeStatus="unresolved")
                    if path in root.dirty:
                        info["reason"] = "worktree differs from pinned XAML"
                    elif "target" not in link:
                        info["reason"] = "name missing, ambiguous or outside supported root markup scope"
                    else:
                        info.update(status="same-document name candidate", target=dict(link["target"], file=path),
                                    reason="unique literal name outside unsupported scopes; WPF binding not evaluated")
                    markup.append(info)
                site["markupReferences"] = markup
            if inline_part is not None:
                if path in root.dirty:
                    site["inlineTemplatePart"] = {"status": "unresolved", "runtimeStatus": "unresolved",
                                                  "reason": "worktree differs from pinned XAML"}
                else:
                    site["inlineTemplatePart"] = {
                        "status": "inline template declaration", "runtimeStatus": "unresolved",
                        "evidence": "unique literal owner and part in same-document inline ControlTemplate",
                        "reason": "runtime template instance, FindName and bindings are not evaluated",
                        **{k: dict(v, file=path) for k, v in inline_part.items()}}
            for event, val in bindings.items():
                direct = event != "Command" and IDENT.fullmatch(val)
                found = list(graph.handlers.get((cls,val), {}).values()) if direct and cls else []
                b = {"event":event,"value":short(val),"status":"unresolved"}
                if not direct:
                    b["reason"] = "markup or command needs runtime binding"
                    command = commands.get(site_id) if event == "Command" else None
                    if command is not None:
                        if path in root.dirty:
                            b["reason"] = "worktree differs from pinned XAML"
                        else:
                            handlers = []
                            for kind, name in (("CanExecute", command["binding"]["canExecute"]), ("Executed", command["binding"]["executed"])):
                                candidates = list(graph.handlers.get((cls, name), {}).values())
                                if len(candidates) != 1 or candidates[0]["file"] in root.dirty:
                                    handlers = []
                                    break
                                handler = candidates[0]
                                handlers.append({"event": kind, "symbolId": handler["id"], "file": handler["file"], "line": handler["line"]})
                            if len(handlers) == 2:
                                b.update(status="static routed-command candidate", runtimeStatus="unresolved",
                                         evidence="unique literal root RoutedCommand and root Window.CommandBinding",
                                         key=command["key"], useColumn=command["useColumn"],
                                         resource=dict(command["resource"], file=path),
                                         commandBinding={"file": path, "line": command["binding"]["line"], "column": command["binding"]["column"]},
                                         handlers=handlers, reason="routing target, focus, CanExecute result and invocation are not evaluated")
                                starts.update(handler["symbolId"] for handler in handlers)
                            else:
                                b["reason"] = "static resource declared; root command handler missing, ambiguous or dirty"
                elif len(found) == 1 and found[0]["file"] in root.dirty:
                    b["reason"] = "worktree differs from pinned route source"
                elif len(found) == 1:
                    b.update(status="resolved definition", symbolId=found[0]["id"], evidence="exact class + handler name")
                    starts.add(found[0]["id"])
                elif len(found) > 1:
                    b["reason"] = "ambiguous method"
                elif not graph.app_assembly:
                    b["reason"] = "WPF source assembly not uniquely identified"
                else:
                    b["reason"] = "no matching indexed method"
                site["bindings"].append(b)
            if not bindings:
                site["status"] = ("markup evidence only" if local_links or (inline_part is not None and path not in root.dirty)
                                  else "no handler on element")
            out["sites"].append(site)
    # Programmatic menus can have no XAML. Do not equate any source string with a working button.
    slots = max(0, limit - len(out["sites"]))
    if slots:
        locations = root.source_hits(query, slots + 1)
        if len(locations) > slots:
            out["truncated"] = True
        source = {(f,n):set() for f,n in locations[:slots]}
        if source:
            for rows in (graph.calls, graph.refs):
                for e in rows:
                    key = (e.get("file"),e.get("line"))
                    caller = e.get("callerId")
                    if key in source and key[0] not in root.dirty and caller in graph.ids:
                        source[key].add(caller)
        for (f,n), candidates in source.items():
            ordered = sorted(candidates)
            site = {"file":f,"line":n,"evidence":"source text","status":"not a verified UI binding"}
            if ordered:
                site.update(candidates=ordered[:3], candidateEvidence="heuristic: indexed caller on matching line")
                starts.update(ordered[:3])
            out["sites"].append(site)
    # Only exact identifier matches from nearby TODO text. A text mention is not a call edge.
    names = [(query, "query")]
    if include_docs:
        tokens = dict.fromkeys(re.findall(r"\b[A-Z][A-Za-z0-9_]{3,}\b", "\n".join(d["text"] for d in docs)))
        names.extend((s, "identifier in TODO excerpt") for s in tokens if s != query and not s.isupper())
    summarized = set()
    def add(d, why):
        if d["id"] in summarized or len(out["symbols"]) >= limit:
            return
        summarized.add(d["id"])
        out["symbols"].append(dict(symbol_summary(d), evidence=why))
    for sid in sorted(starts):
        add(graph.ids[sid],"indexed definition at route candidate")
    for s, why in names:
        for d in graph.names.get(s.casefold(), []):
            if len(out["symbols"]) >= limit:
                out["truncated"] = True
                break
            add(d,why)
            if str(d.get("kind", "")).casefold() == "method":
                starts.add(d["id"])
    out["calls"], cut = graph.path(starts, depth, limit)
    out["truncated"] |= cut or bool(root.notes)
    root.ensure_current_head()
    return fit(out, ("sites","symbols","calls","todo"))


def xaml_routes(repo, index, query, limit=20, depth=3, *, verifiedRepoSha=None):
    """Navigation candidates; only calls tagged semantic come from Roslyn, never inferred event invocations."""
    return run(repo,index,query,limit,depth,False,verifiedRepoSha=verifiedRepoSha)


def task_context(repo, index, query, limit=20, *, verifiedRepoSha=None):
    """Pinned, bounded TODO + UI + code evidence for one task/keyword."""
    return run(repo,index,query,limit,3,True,verifiedRepoSha=verifiedRepoSha)


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("command", choices=("routes","context"))
    cli.add_argument("query")
    cli.add_argument("--repo", required=True, type=Path)
    cli.add_argument("--index", required=True, type=Path)
    cli.add_argument("--limit", type=int, default=20)
    cli.add_argument("--depth", type=int, default=3)
    args = cli.parse_args()
    try:
        index = json.loads(args.index.read_text(encoding="utf-8-sig"))
        answer = (xaml_routes(args.repo,index,args.query,args.limit,args.depth) if args.command=="routes"
                  else task_context(args.repo,index,args.query,args.limit))
        print(json.dumps(answer, ensure_ascii=False, separators=(",",":")))
    except (ValueError, KeyError, OSError, subprocess.SubprocessError) as err:
        cli.exit(1, str(err)+"\n")

#!/usr/bin/env python3
"""Structural acceptance checks for the three AppStore UML diagrams."""
from __future__ import annotations

import json
import re
import unittest
import xml.etree.ElementTree as ET
from html import unescape
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
UML = ROOT / "docs" / "UML"


def plain(value: str | None) -> str:
    return re.sub(r"<[^>]*>", "", unescape(value or "")).strip()


def cells(filename: str) -> list[ET.Element]:
    root = ET.parse(UML / filename).getroot()
    return root.findall(".//mxCell")


class UseCaseDiagramTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.cells = cells("use_case.drawio")
        cls.vertices = {c.get("id"): c for c in cls.cells if c.get("vertex") == "1"}
        cls.edges = [c for c in cls.cells if c.get("edge") == "1"]
        cls.labels = [plain(c.get("value")) for c in cls.vertices.values()]

    def test_has_guest_client_admin_and_system_boundary(self) -> None:
        actors = {plain(c.get("value")) for c in self.vertices.values()
                  if c.get("style", "").startswith("shape=umlActor;")}
        self.assertEqual(actors, {"Гость", "Клиент", "Администратор"})
        self.assertIn("Система AppStore", self.labels)

    def test_all_diagram_labels_are_russian(self) -> None:
        for label in self.labels:
            self.assertRegex(label, r"[А-Яа-яЁё]")

    def test_capabilities_by_actor(self) -> None:
        expected = {
            "Гость": {"Регистрация", "Вход в систему"},
            "Клиент": {"Просмотр каталога", "Поиск приложений", "Фильтрация приложений",
                       "Сортировка приложений", "Просмотр карточки приложения", "Установка приложения",
                       "Удаление установленного приложения", "Отмена или повтор установки",
                       "Просмотр или изменение профиля", "Смена пароля", "Смена языка", "Смена темы",
                       "Оценка приложения"},
            "Администратор": {"Добавление приложения", "Редактирование приложения",
                              "Удаление записи каталога", "Восстановление каталога"},
        }
        label = {key: plain(c.get("value")) for key, c in self.vertices.items()}
        self.assertEqual(len(self.edges), 19)
        self.assertEqual(sum(c.get("style", "").startswith("ellipse;") for c in self.vertices.values()), 19)
        for actor, actions in expected.items():
            self.assertEqual({label[e.get("target")] for e in self.edges if label[e.get("source")] == actor}, actions)

    def test_direct_associations_without_arrows(self) -> None:
        for edge in self.edges:
            for prop in ("startArrow=none;", "endArrow=none;", "noEdgeStyle=1;"):
                self.assertIn(prop, edge.get("style", ""))
            self.assertIsNone(edge.find(".//Array[@as='points']"))

    def test_use_case_report_paragraph_has_count_and_actor_names(self) -> None:
        data = json.loads((ROOT / "docs" / "report.json").read_text())
        paragraph = next(b["text"] for b in data["blocks"] if "@рис:uc_fig" in b.get("text", ""))
        for term in ("19 вариантов использования", "три актора", "гость", "клиент", "администратор"):
            self.assertIn(term, paragraph.lower())

    def test_use_case_diagram_mentions_correct_actor_capabilities(self) -> None:
        text = (UML / "use_case.md").read_text()
        for term in ("Гость", "Клиент", "Администратор", "UserRole", "19"):
            self.assertIn(term, text)

    def test_all_use_case_edges_have_resolvable_endpoints(self) -> None:
        ids = set(self.vertices)
        self.assertGreaterEqual(len(self.edges), 19)
        for edge in self.edges:
            with self.subTest(edge=edge.get("id")):
                self.assertIn(edge.get("source"), ids)
                self.assertIn(edge.get("target"), ids)


def class_boxes(cells_list):
    """Классы и интерфейсы диаграммы: блоки-таблицы (shape=table) по образцу методички."""
    out = {}
    for cell in cells_list:
        style = cell.get("style") or ""
        if cell.get("vertex") != "1" or cell.get("parent") != "1" or "shape=table;" not in style:
            continue
        name = re.sub(r"^«[^»]*»\s*", "", plain(cell.get("value"))).strip()
        out[name] = cell
    return out


def table_rows(cells_list, table_cell):
    return [c for c in cells_list if c.get("parent") == table_cell.get("id")]


def row_cell(cells_list, row):
    return next(c for c in cells_list if c.get("parent") == row.get("id"))


def is_divider(cell):
    return "top=1" in (cell.get("style") or "")



def group_frames(cells_list):
    out = {}
    for cell in cells_list:
        style = cell.get("style") or ""
        if cell.get("vertex") == "1" and "dashPattern" in style:
            out[plain(cell.get("value"))] = cell
    return out


def geometry(cell):
    g = cell.find("mxGeometry")
    return (float(g.get("x", 0)), float(g.get("y", 0)),
            float(g.get("width", 0)), float(g.get("height", 0)))


class ClassDiagramTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.cells = cells("class_diagram.drawio")
        cls.vertices = {c.get("id"): c for c in cls.cells if c.get("vertex") == "1"}
        cls.edges = [c for c in cls.cells if c.get("edge") == "1"]
        cls.by_name = class_boxes(cls.cells)
        cls.frames = group_frames(cls.cells)

    def test_contains_core_classes_and_interfaces(self) -> None:
        required = {"IApp", "App", "IUser", "User", "IAuthService", "AuthService",
                    "IRepository", "BaseRepository", "MainViewModel", "MainWindow",
                    "ViewModelBase", "PostgreSQLRepEF", "PostgreDbContext"}
        self.assertTrue(required.issubset(self.by_name), f"missing: {required - set(self.by_name)}")
        self.assertIn("«interface»", plain(self.by_name["IRepository"].get("value")))
        self.assertNotIn("«", plain(self.by_name["App"].get("value")))

    def test_blocks_are_only_classes_and_interfaces(self) -> None:
        """Других стереотипов, кроме «interface», на схеме быть не должно."""
        interfaces = set()
        for name, cell in self.by_name.items():
            match = re.match(r"«([^»]*)»", plain(cell.get("value")))
            if match:
                interfaces.add(name)
                self.assertEqual(match.group(1), "interface", f"{name}: чужой стереотип")
        self.assertEqual(interfaces, {"IApp", "IUser", "IUsersApps", "IRepository",
                                      "IAuthService", "IUndoRedoService", "IThemeService"})
        self.assertFalse([c for c in self.cells
                          if (c.get("style") or "").startswith("swimlane;")],
                         "остались блоки старого формата")

    def test_each_block_has_two_sections_with_one_divider(self) -> None:
        for name, cell in self.by_name.items():
            rows = table_rows(self.cells, cell)
            start = 50 if "«interface»" in plain(cell.get("value")) else 30
            height = geometry(cell)[3]
            with self.subTest(box=name):
                self.assertEqual(height, start + 30 * len(rows), "высота не кратна строкам 30 ед.")
                dividers = [i for i, row in enumerate(rows) if is_divider(row_cell(self.cells, row))]
                self.assertEqual(len(dividers), 1, "разделитель секций должен быть один")
                self.assertGreaterEqual(dividers[0], 1, "секция атрибутов не может быть нулевой")

    def test_empty_section_keeps_one_blank_row(self) -> None:
        for name in ("IRepository", "BaseRepository"):
            rows = table_rows(self.cells, self.by_name[name])
            first = row_cell(self.cells, rows[0])
            with self.subTest(box=name, section="attributes"):
                self.assertEqual(plain(first.get("value")), "", "пустая секция атрибутов")
                self.assertFalse(is_divider(first))
                self.assertTrue(is_divider(row_cell(self.cells, rows[1])))
        for name in ("IApp", "IUser", "App", "User", "MainWindow", "AddEditWindow",
                     "ProfilePopup", "ProfileViewModel"):
            rows = table_rows(self.cells, self.by_name[name])
            last = row_cell(self.cells, rows[-1])
            with self.subTest(box=name, section="operations"):
                self.assertEqual(plain(last.get("value")), "", "пустая секция операций")
                self.assertTrue(is_divider(last))


    def test_layers_are_grouped_top_to_bottom(self) -> None:
        expected = ["Views", "ViewModels", "Services", "Storage", "Models"]
        self.assertEqual(list(self.frames), expected)
        tops = [geometry(self.frames[name])[1] for name in expected]
        self.assertEqual(tops, sorted(tops), "слои должны идти сверху вниз")
        for name, frame in self.frames.items():
            fx, fy, fw, fh = geometry(frame)
            inside = [cls for cls, cell in self.by_name.items()
                      if fx < geometry(cell)[0] < fx + fw and fy < geometry(cell)[1] < fy + fh]
            with self.subTest(group=name):
                self.assertTrue(inside, f"группа {name} пуста")

    def test_class_boxes_do_not_overlap(self) -> None:
        boxes = [(name,) + geometry(cell) for name, cell in self.by_name.items()]
        for i, (n1, x1, y1, w1, h1) in enumerate(boxes):
            for n2, x2, y2, w2, h2 in boxes[i + 1:]:
                overlap = (x1 < x2 + w2 and x2 < x1 + w1 and y1 < y2 + h2 and y2 < y1 + h1)
                with self.subTest(pair=(n1, n2)):
                    self.assertFalse(overlap, f"{n1} пересекается с {n2}")

    def test_class_diagram_uses_latin_identifiers_only(self) -> None:
        for cell in self.cells:
            value = plain(cell.get("value"))
            with self.subTest(cell=cell.get("id")):
                self.assertIsNone(re.search(r"[А-Яа-яЁё]", value), f"кириллица: {value}")

    def test_core_interface_realizations_and_hierarchy(self) -> None:
        pairs = {(e.get("source"), e.get("target")) for e in self.edges}
        realizations = {(e.get("source"), e.get("target")) for e in self.edges
                        if "dashed=1" in (e.get("style") or "") and "endArrow=block" in (e.get("style") or "")}
        self.assertIn((self.by_name["App"].get("id"), self.by_name["IApp"].get("id")), realizations)
        self.assertIn((self.by_name["User"].get("id"), self.by_name["IUser"].get("id")), realizations)
        self.assertIn((self.by_name["UsersApps"].get("id"),
                       self.by_name["IUsersApps"].get("id")), realizations)
        self.assertIn((self.by_name["BaseRepository"].get("id"),
                       self.by_name["IRepository"].get("id")), realizations)
        self.assertIn((self.by_name["PostgreSQLRepEF"].get("id"),
                       self.by_name["BaseRepository"].get("id")), pairs)
        self.assertNotIn((self.by_name["PostgreSQLRepEF"].get("id"),
                          self.by_name["IRepository"].get("id")), pairs)

    def test_all_class_links_resolve(self) -> None:
        ids = {box.get("id") for box in self.by_name.values()}
        self.assertGreaterEqual(len(self.edges), 21)
        for edge in self.edges:
            with self.subTest(edge=edge.get("id")):
                self.assertIn(edge.get("source"), ids)
                self.assertIn(edge.get("target"), ids)


    def test_context_displays_all_entity_sets(self) -> None:
        source = (ROOT / "AppStore.Core/Data/PostgreSQLRepEF.cs").read_text()
        entities = set(re.findall(r"public DbSet<([A-Za-z]+)> (\w+)", source))
        self.assertEqual(len(entities), 11)
        rows = table_rows(self.cells, self.by_name["PostgreDbContext"])
        visible = " ".join(unescape(row_cell(self.cells, row).get("value", "")) for row in rows)
        for entity, name in entities:
            self.assertIn(entity, self.by_name, f"Нет отдельного блока для {entity}")
            self.assertIn(f"{name}: DbSet<{entity}>", visible)

    def test_direction_for_view_models_and_context(self) -> None:
        links = {(e.get("source"), e.get("target")): e.get("style") for e in self.edges}
        for src, dst in [("MainWindow", "MainViewModel"), ("ProfilePopup", "ProfileViewModel"),
                         ("AddEditWindow", "AddEditAppViewModel"), ("PostgreSQLRepEF", "PostgreDbContext")]:
            style = links[self.by_name[src].get("id"), self.by_name[dst].get("id")]
            self.assertIn("endArrow=open;", style)
            self.assertNotIn("dashed=1", style)


class ErdDiagramTests(unittest.TestCase):
    def test_fields_and_foreign_keys_match_ef_snapshot(self) -> None:
        snapshot = (ROOT / "AppStore.Core/Data/Migrations/PostgreDbContextModelSnapshot.cs").read_text()
        parts = snapshot.split('modelBuilder.Entity("AppStore.Core.Data.')[1:]
        tables, fields, refs = {}, {}, set()
        for part in parts:
            entity = part.split('"')[0]
            table = re.search(r'b.ToTable\("(\w+)"', part)
            if table:
                tables[entity] = table[1]
                fields[entity] = dict(re.findall(r'b.Property<[^>]+>\("(\w+)"\)[^;]+?HasColumnName\("(\w+)"', part))
        for part in parts:
            entity = part.split('"')[0]
            for target, key in re.findall(r'b.HasOne\("AppStore.Core.Data.(\w+)"[^;]*?HasForeignKey\("(\w+)"', part):
                refs.add(frozenset([(tables[entity], fields[entity][key]), (tables[target], "id")]))
        data = cells("erd.drawio")
        boxes = {node.get("id"): plain(node.get("value")) for node in data if "shape=table;" in node.get("style", "")}
        rows = {row.get("id"): (boxes[row.get("parent")], plain(table_rows(data, row)[-1].get("value")))
                for row in data if row.get("parent") in boxes}
        links = [frozenset((rows[e.get("source")], rows[e.get("target")])) for e in data if e.get("edge")]
        self.assertCountEqual(boxes.values(), tables.values())
        self.assertCountEqual(rows.values(), [(tables[cls], col) for cls, attrs in fields.items() for col in attrs.values()])
        self.assertCountEqual(links, refs)


class SequenceDiagramTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls) -> None:
        cls.cells = cells("sequence_diagram.drawio")
        cls.vertices = [c for c in cls.cells if c.get("vertex") == "1"]
        cls.lifelines = {c.get("id"): c for c in cls.vertices
                         if (c.get("style") or "").startswith("shape=umlLifeline;")}
        cls.edges = [c for c in cls.cells if c.get("edge") == "1"]
        cls.labels = [plain(c.get("value")) for c in cls.vertices]
        cls.message_labels = [plain(e.get("value")) for e in cls.edges]

    def test_participants_are_named_with_colon_prefix(self) -> None:
        names = {plain(c.get("value")) for c in self.lifelines.values()}
        expected = {"User", ":ApplicationApp", ":CompositionRoot", ":LoginWindow",
                    ":IAuthService", ":IRepository", ":MainWindow"}
        self.assertEqual(names, expected)

    def test_calls_and_returns_have_standard_arrowheads(self) -> None:
        for edge in self.edges:
            style = edge.get("style") or ""
            if "endArrow=none" in style:
                continue  # разделитель операндов
            with self.subTest(edge=edge.get("id")):
                if "dashed=1" in style:
                    self.assertIn("endArrow=open", style)
                else:
                    self.assertIn("endArrow=block", style)

    def test_returns_are_italic_and_labels_are_latin(self) -> None:
        raw = [e.get("value") or "" for e in self.edges]
        italics = [v for v in raw if "<i>" in v]
        self.assertGreaterEqual(len(italics), 4, "возвраты должны быть курсивом")
        for cell in self.cells:
            value = plain(cell.get("value"))
            with self.subTest(cell=cell.get("id")):
                self.assertIsNone(re.search(r"[А-Яа-яЁё]", value), f"кириллица: {value}")

    def test_alt_and_opt_fragments_are_present(self) -> None:
        labels = " ".join(self.labels).casefold()
        self.assertIn("alt", labels)
        self.assertIn("opt", labels)
        self.assertIn("[user found and password correct]", labels)
        self.assertIn("[else]", labels)
        self.assertIn("[dialogresult == true]", labels)
        messages = " ".join(self.message_labels).casefold()
        for expected in ("login(login, password)", "getuserbylogin(login)",
                         "verifypassword(password, hash)", "dialogresult = true",
                         "showdialog()", "opencatalog()", "show()"):
            with self.subTest(message=expected):
                self.assertIn(expected, messages)

    def test_login_calls_and_conditions(self) -> None:
        nodes = {n.get("id"): n for n in self.cells}
        for name, owner in [("VerifyPassword", "v5"), ("ShowError", "v4"), ("OpenCatalog", "v2")]:
            edge = next(e for e in self.edges if name in e.get("value", ""))
            x, _, width, _ = geometry(nodes[owner])
            points = [p for p in edge.findall("mxGeometry/mxPoint")
                      if p.get("as") in ("sourcePoint", "targetPoint")]
            self.assertEqual([float(p.attrib["x"]) for p in points], [x + width / 2] * 2)
            if name == "VerifyPassword":
                self.assertLess(float(points[-1].attrib["y"]), geometry(nodes["v8"])[1])
        self.assertIn("loop", self.labels)
        self.assertNotIn("EnterCredentials()", self.message_labels)

    def test_activation_bars_are_uniform_width(self) -> None:
        bars = [c for c in self.vertices
                if plain(c.get("value")) == "" and "shape=umlLifeline" not in (c.get("style") or "")
                and geometry(c)[2] == 10]
        self.assertGreaterEqual(len(bars), 4, "полосы активации не найдены")
        widths = {geometry(b)[2] for b in bars}
        self.assertEqual(widths, {10}, "ширина полос активации должна быть одинаковой")

    def test_sequence_markdown_matches_control_flow(self) -> None:
        text = (ROOT / "docs" / "UML" / "sequence_diagrams.md").read_text()
        for token in ("alt", "opt", "DialogResult", "Login", "MainWindow"):
            with self.subTest(token=token):
                self.assertIn(token, text)


class EdgeQualityTests(unittest.TestCase):
    """Линии не идут по блокам и не ложатся друг на друга; стрелки — на линиях жизни."""

    def test_no_edge_crosses_a_class_box_or_another_edge(self) -> None:
        from scripts.diagrams import check_edges

        with self.subTest(scheme="class"):
            self.assertTrue(check_edges.check_class())
        with self.subTest(scheme="sequence"):
            self.assertTrue(check_edges.check_sequence())


if __name__ == "__main__":
    unittest.main(verbosity=2)

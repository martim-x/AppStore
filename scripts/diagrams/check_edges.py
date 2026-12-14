#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""Проверка схем: линии не по блокам и не поверх друг друга, стрелки на линиях жизни."""
from __future__ import annotations

import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

UML = Path(__file__).resolve().parents[2] / "docs" / "UML"


def cells(name):
    return ET.parse(UML / name).getroot().findall(".//mxCell")


def geom(cell):
    g = cell.find("mxGeometry")
    return tuple(float(g.get(k, 0)) for k in ("x", "y", "width", "height"))


def anchor(cell_id, style, prefix, boxes):
    x, y, w, h = boxes[cell_id]
    mx = re.search(prefix + r"X=([\d.]+);", style)
    my = re.search(prefix + r"Y=([\d.]+);", style)
    fx = float(mx.group(1)) if mx else 0.5
    fy = float(my.group(1)) if my else 0.5
    return x + w * fx, y + h * fy


def polyline(cell, boxes):
    style = cell.get("style") or ""
    src, tgt = cell.get("source"), cell.get("target")
    pts = [anchor(src, style, "exit", boxes)]
    g = cell.find("mxGeometry")
    if g is not None:
        arr = g.find("./Array[@as='points']")
        if arr is not None:
            pts += [(float(p.get("x")), float(p.get("y"))) for p in arr.findall("mxPoint")]
    pts.append(anchor(tgt, style, "entry", boxes))
    return pts


def segments(pts):
    out = []
    for i in range(len(pts) - 1):
        (x1, y1), (x2, y2) = pts[i], pts[i + 1]
        if abs(x1 - x2) < 0.5 and abs(y1 - y2) < 0.5:
            continue
        out.append((x1, y1, x2, y2))
    return out


def check_class():
    cs = cells("class_diagram.drawio")
    boxes, names = {}, {}
    for c in cs:
        if c.get("vertex") == "1" and c.get("parent") == "1" and "shape=table;" in (c.get("style") or ""):
            boxes[c.get("id")] = geom(c)
            names[c.get("id")] = re.sub(r"^«[^»]*»\s*", "", re.sub(r"<[^>]+>", "", c.get("value") or "")).strip()
    problems = []
    segs = []
    for e in cs:
        if e.get("edge") != "1":
            continue
        src, tgt = e.get("source"), e.get("target")
        if src not in boxes or tgt not in boxes:
            continue
        for (x1, y1, x2, y2) in segments(polyline(e, boxes)):
            segs.append((e.get("id"), x1, y1, x2, y2))
            for bid, (rx, ry, rw, rh) in boxes.items():
                if bid in (src, tgt):
                    continue
                if abs(x1 - x2) < 0.5:
                    if rx + 2 < x1 < rx + rw - 2 and not (max(y1, y2) <= ry + 2 or min(y1, y2) >= ry + rh - 2):
                        problems.append(f"{e.get('id')} идёт по блоку {names.get(bid, bid)}")
                elif abs(y1 - y2) < 0.5:
                    if ry + 2 < y1 < ry + rh - 2 and not (max(x1, x2) <= rx + 2 or min(x1, x2) >= rx + rw - 2):
                        problems.append(f"{e.get('id')} идёт по блоку {names.get(bid, bid)}")
    # наложения: коллинеарные отрезки разных рёбер с общим участком
    for i, (e1, x1, y1, x2, y2) in enumerate(segs):
        for (e2, a1, b1, a2, b2) in segs[i + 1:]:
            if e1 == e2:
                continue
            if abs(x1 - x2) < 0.5 and abs(a1 - a2) < 0.5 and abs(x1 - a1) < 4:
                lo1, hi1 = sorted((y1, y2))
                lo2, hi2 = sorted((b1, b2))
                if min(hi1, hi2) - max(lo1, lo2) > 4:
                    problems.append(f"{e1} и {e2} лежат друг на друге (вертикаль x={x1:.0f})")
            if abs(y1 - y2) < 0.5 and abs(b1 - b2) < 0.5 and abs(y1 - b1) < 4:
                lo1, hi1 = sorted((x1, x2))
                lo2, hi2 = sorted((a1, a2))
                if min(hi1, hi2) - max(lo1, lo2) > 4:
                    problems.append(f"{e1} и {e2} лежат друг на друге (горизонталь y={y1:.0f})")
    print(f"КЛАССЫ: блоков {len(boxes)}, сегментов {len(segs)}, проблем {len(problems)}")
    for p in problems:
        print("  -", p)
    return not problems


def check_sequence():
    cs = cells("sequence_diagram.drawio")
    lives = {}
    for c in cs:
        if c.get("vertex") == "1" and (c.get("style") or "").startswith("shape=umlLifeline;"):
            x, y, w, h = geom(c)
            lives[c.get("id")] = (x + w / 2, y, y + h)
    problems = []
    for e in cs:
        if e.get("edge") != "1" or "endArrow=none" in (e.get("style") or ""):
            continue  # разделитель операндов, а не сообщение
        g = e.find("mxGeometry")
        sp = g.find("mxPoint[@as='sourcePoint']") if g is not None else None
        tp = g.find("mxPoint[@as='targetPoint']") if g is not None else None
        if sp is None or tp is None:
            problems.append(f"{e.get('id')}: нет свободных точек — ребро не проверить")
            continue
        x1, y1 = float(sp.get("x")), float(sp.get("y"))
        x2, y2 = float(tp.get("x")), float(tp.get("y"))
        ends = []
        for px, py in ((x1, y1), (x2, y2)):
            on = any(abs(px - cx) <= 8 and top - 4 <= py <= bottom + 4 for cx, top, bottom in lives.values())
            ends.append(on)
        if not all(ends):
            problems.append(f"{e.get('id')} ({e.get('value')}): стрелка уходит в пустоту")
    print(f"ПОСЛЕДОВАТЕЛЬНОСТЬ: линий жизни {len(lives)}, проблем {len(problems)}")
    for p in problems[:12]:
        print("  -", p)
    return not problems


if __name__ == "__main__":
    ok_class = check_class()
    ok_seq = check_sequence()
    sys.exit(0 if ok_class and ok_seq else 1)

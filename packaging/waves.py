"""Per-user library. The loopback port changes every session, so browser storage is unsuitable."""
import contextlib
import json
import math
import os
from pathlib import Path
import sqlite3


def validate(w):
    if (not isinstance(w, dict) or set(w) != {"unit", "text", "method", "harmonics"}
            or w["unit"] not in ("Pa", "mmHg", "dyn/cm²", "kPa", "m³/s", "mL/s", "cm³/s", "L/min", "m/s", "cm/s")
            or w["method"] not in ("linear", "quadratic", "spline", "fourier")
            or type(w["harmonics"]) is not int or not 1 <= w["harmonics"] <= 32
            or not isinstance(w["text"], str) or len(w["text"].encode()) > 524288):
        raise ValueError("波形类型、谐波数或大小无效")
    rows = w["text"].strip().splitlines()
    if rows and rows[0].lower().replace(" ", "") == "time_s,value":
        rows.pop(0)
    minimum = {"fourier": 2*w["harmonics"]+2, "quadratic": 3}.get(w["method"], 2)
    if not minimum <= len(rows) <= 20000:
        raise ValueError("请核对波形采样点数")
    previous = None
    for row in rows:
        t, value = map(float, row.split(","))
        if not (math.isfinite(t) and math.isfinite(value) and (t == 0 if previous is None else t > previous)):
            raise ValueError("波形须从 0 开始，时间严格递增且数据有限")
        previous = t


def library(body):
    action = body.get("action")
    name = body.get("name", "")
    if action not in ("list", "get", "save", "delete"):
        raise ValueError("未知波形库操作")
    if action != "list" and (not isinstance(name, str) or not name.strip() or len(name) > 60 or not name.isprintable()):
        raise ValueError("波形名须为 1–60 个可显示字符")
    if action == "save":
        validate(body.get("wave"))
    base = Path(os.environ.get("LOCALAPPDATA") or Path.home()/".local/share") / "EONStudio"
    path = base/"waves.sqlite3"
    if action == "list" and not path.is_file():
        return {"names": []}
    try:
        base.mkdir(parents=True, exist_ok=True)
        with contextlib.closing(sqlite3.connect(path)) as db, db:
            db.execute("CREATE TABLE IF NOT EXISTS waves(name TEXT PRIMARY KEY, wave TEXT NOT NULL)")
            if action == "get":
                row = db.execute("SELECT wave FROM waves WHERE name=?", (name,)).fetchone()
                if not row:
                    raise ValueError("此波形已被删除，请重新打开波形库")
                w = json.loads(row[0])
                validate(w)
                return {"wave": w}
            if action == "save":
                db.execute("INSERT INTO waves VALUES(?,?)", (name, json.dumps(body["wave"], ensure_ascii=False)))
            if action == "delete":
                db.execute("DELETE FROM waves WHERE name=?", (name,))
            return {"names": [row[0] for row in db.execute("SELECT name FROM waves ORDER BY name")]}
    except sqlite3.IntegrityError as exc:
        raise ValueError("波形名称已存在，请换一个名称") from exc
    except (sqlite3.Error, OSError) as exc:
        raise ValueError("本地波形库无法读写，请检查用户数据目录") from exc

"""Stage typed examples and the corresponding defaults for native 0D blocks."""
import json
from pathlib import Path
import runpy
import sys

def build(engine):
    api=runpy.run_path(str(engine/"gui/server.py"))
    fields=json.loads((engine/"parameters.json").read_bytes())["zero"]
    examples={}
    defaults={}
    for path in sorted((engine/"examples").rglob("*.yaml")):
        model=api["parse_model"](path.read_text(encoding="utf-8-sig"))
        examples[path.stem]=model
    for site in ("arm","wrist"):
        key="cuff_"+site
        examples[key]=api["yaml"].safe_load((engine/"cases"/(key+".yaml")).read_text(encoding="utf-8"))
    for cfg in examples.values():
        for m in cfg["modules"]:
            key=m["type"]
            if key=="Chamber":
                key+="/"+m["activation"]
            if key not in fields and key in ("Cuff","CuffSegment"):
                # The transient cuff extension supplies its own template, outside the periodic schema.
                fields[key]={k:dict(type="text" if isinstance(v,str) else "real",study=not isinstance(v,str),
                                    optional=False,domain="nonnegative") for k,v in m.items()}
            params={k:v for k,v in m.items() if k not in ("type","name","from","to")}
            defaults.setdefault(key,params)
    result=dict(examples=examples,fields=fields,defaults=defaults)
    (engine/"native-models.json").write_text(json.dumps(result,ensure_ascii=False,allow_nan=False),encoding="utf-8")

if __name__=="__main__":
    build(Path(sys.argv[1]).resolve())

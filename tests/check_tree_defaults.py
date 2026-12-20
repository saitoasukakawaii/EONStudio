"""Real one-cycle native solves on new artery modules in the unified canvas."""
import json
import math
import sys
from pathlib import Path
from playwright.sync_api import expect
from workbench_session import workbench

engine=Path(sys.argv[1]).resolve()/"engine"
with workbench(engine) as (page,enter,errors):
    cases={
        "ADAN77":(77,31,"RCR","m³/s",1), "Willis33":(33,11,"RCR","m³/s",1),
        "JCJ58":(58,28,"singleTree","m³/s",1), "Matthys37":(37,16,"R","m³/s",.827),
        "ADAN17":(17,8,"RCR","m³/s",1), "JCJ9":(9,5,"RCR","m³/s",1),
        "Wrist7":(7,2,"R","Pa",1), "Arm5":(5,2,"R","Pa",1), "Tree55":(55,28,"RCR","m³/s",1),
    }
    def save():
        with page.expect_download() as dl:page.click("#save-workspace")
        path=dl.value.path()
        doc=json.loads(path.read_text(encoding="utf8"))["canvas"]
        return path,doc

    enter("/multiscale.html?study=unified")
    for name in (sys.argv[2:] or cases):
        count,total,kind,unit,period=cases[name]
        print("Testing",name,flush=True)
        page.click("#new")
        item='.palette-item[data-type="'+name+'"]'
        if name in ("ADAN77","JCJ58","Tree55"):
            page.drag_and_drop(item,"#stage",target_position={"x":170,"y":45})
        else:
            page.click(item)
        expect(page.locator(".node.network")).to_have_count(1)
        expect(page.locator('body')).to_have_attribute('data-solver','tree')
        path,canvas=save()
        graph=canvas["workspace"]["graph"]
        assert len(graph["nodes"][0]["params"]["config"]["network"])==count
        trial,=canvas["trials"]
        assert float(trial["duration"])==period and int(trial["steps"])==200
        states=dict(trial["states"])
        inlet,=[s for label,s in trial["states"] if label.endswith(".in")]
        assert inlet["unit"]==unit and inlet["repeat"]
        assert len(states)==total+1
        assert sum(s.get("load",{}).get("kind")==kind for s in states.values())==total
        if name=="ADAN77":
            law=states["vertebral_R.out"]["load"]["params"]
            assert law["Rp"]==1810426462.5 and law["Rd"]==7241705849.9
        if name=="Matthys37":
            law=states["RightCarotid.out"]["load"]["params"]
            assert law["R"]==2670000000 and law["Pout"]==432.6
        with page.expect_response("**/api/multiscale/tree-wave",timeout=150000) as response:
            page.click("#run")
        r=response.value
        assert r.ok,(name,r.text()[:500])
        result=r.json()
        summary=result["summary"]
        assert summary["intervals"]==200 and len(summary["ports"])==total+1
        assert math.isclose(summary["duration_s"],period)
        ports=summary["ports"]
        assert sum(p["prescribed"]==kind for p in ports)==total
        source,=[p for p in ports if p["end"]=="inlet"]
        assert source["prescribed"]==("pressure" if unit=="Pa" else "flow")
        rows=[list(map(float,s.split(","))) for s in result["csv"].strip().splitlines()[1:]]
        assert len(rows)==200 and all(math.isfinite(x) for row in rows for x in row)
        assert len({row[3] for row in rows})>1 and len({row[4] for row in rows})>1
        expect(page.locator("#tree-wave-result")).to_be_visible()
        expect(page.locator("#tree-cycles")).to_have_value("1")
        print(name,total,kind,"residual (m³)",summary["peak_abs_interval_residual_m3"],flush=True)
        page.click("#tree-close")
        page.click("#new")
        page.set_input_files("#file",path)
        expect(page.locator(".network-port")).to_have_count(total+1)
        page.locator(".node.network b").dblclick()
        expect(page.locator("#tree-unit")).to_have_value(unit)
        expect(page.locator("#tree-data")).to_have_value(inlet["text"])
        expect(page.locator("#tree-defaults")).to_be_visible()
        if name=="ADAN77":
            page.fill("#tree-data","0,0\n1,0")
            page.once("dialog",lambda dialog:dialog.accept())
            page.click("#tree-defaults")
            expect(page.locator("#tree-data")).to_have_value(inlet["text"])
        page.click("#tree-close")
        page.select_option("#outlet-preset",name)
        page.click("#outlet-example")
        _,example=save()
        assert dict(example["trials"][0]["states"])==states
        assert example["workspace"]["graph"]["settings"]==graph["settings"]
    assert not errors,errors
    print("PASS")

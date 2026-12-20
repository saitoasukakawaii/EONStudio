"""Bind upstream editor fields to Studio's display units at the GUI boundary."""
def hooks(gui, replace):
    static = gui / "static"
    main = static / "multiscale.js"
    inspector = static / "inspector.js"
    network = static / "network_editor.js"
    details = static / "vessel_details.js"
    replace(main, 'function field(container,k,v,change,display=k){', '''import {unitView,unitLabel} from "./unit_system.js";
import {fields as clinicalFields} from "./inspector.js";
function field(container,k,v,change,display=k){
    const type=container===$("params")?lookup(selected)?.type:"@global";
    const source=mixedFields(type)[k]?.unit??(k==="P_pa"||k==="initial_pressure_pa"?"Pa":
        type!=="@global"&&!type?.endsWith("1D")?clinicalFields[k]?.[1]:undefined);
    const view=unitView(source);
    if(!view.same){
        display=unitLabel(display,source);
        v=view.to(v);
        const commit=change;
        change=x=>commit(view.from(x));
    }''')
    replace(main,'input.dataset.setting=k;input.value=v;', '''if(view.unit)input.dataset.displayUnit=view.unit;
    if(!view.same)input.dataset.converted=view.unit;
    input.dataset.setting=k;input.value=v;''')
    replace(inspector, 'export const fields = {', '''import {unitView} from "./unit_system.js";
export const fields = {''')
    replace(inspector, '    const [label, unit] = key', '    const [label, source] = key')
    replace(inspector, "    const text = ['name','from','title']", """    const view=unitView(source),unit=view.unit;
    const text = ['name','from','title']""")
    replace(inspector, "恢复默认值 '+defaults[key]", "恢复默认值 '+view.to(defaults[key])")
    replace(inspector, 'value="${esc(raw ?? \'\')}"', 'data-source-unit="${esc(source??\'\')}" value="${esc(view.to(raw) ?? \'\')}"')
    replace(inspector, "next[key] = input.type === 'number' ? input.valueAsNumber : raw;",
            "next[key] = input.type === 'number' ? unitView(input.dataset.sourceUnit).from(input.valueAsNumber) : raw;")
    for indent in ['      ', '    ']:
        replace(inspector, '\n'+indent+"input.value = current(key) ?? '';",
                '\n'+indent+"input.value = unitView(input.dataset.sourceUnit).to(current(key)) ?? '';")
    imports = 'import {setNumber,unitLabel} from "./unit_system.js";\n'
    replace(network, 'export const parameterLabels=', imports+'export const parameterLabels=')
    replace(network, 'const l=el("label",parameterLabels[k]??k),input=el("input");',
            'const source=mixedFields(chosen.kind)[k]?.unit,l=el("label",unitLabel(parameterLabels[k]??k,source)),input=el("input");')
    replace(network, 'input.value=v;input.required=true;input.name=k;', 'setNumber(input,v,source);input.required=true;input.name=k;')
    replace(network, '[i.name,i.valueAsNumber]', '[i.name,i.nativeValue()]')
    replace(details, 'export function vesselDetails(', imports+'import {mixedFields} from "./parameter_model.js";\nexport function vesselDetails(')
    replace(details, 'label.textContent=parameterLabels[key];', 'const source=mixedFields(current.kind)[key]?.unit;label.textContent=unitLabel(parameterLabels[key],source);')
    replace(details, 'input.value=value;input.oninput=validate;', 'setNumber(input,value,source);input.oninput=validate;')
    replace(details, '[el.name,el.valueAsNumber]', '[el.name,el.nativeValue()]')

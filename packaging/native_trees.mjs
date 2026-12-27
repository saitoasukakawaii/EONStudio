// Generate the native client's offline preset data with the same code as the unified canvas.
import {readFileSync,writeFileSync} from "node:fs";
import {join,resolve} from "node:path";
import {pathToFileURL} from "node:url";
const engine=resolve(process.argv[2]),base=join(engine,"gui/static");
const load=file=>import(pathToFileURL(join(base,file)).href);
const [{arterialTree,modules},{treeExample},{treeDefaults},{outlets}]=await Promise.all(
    ["tree_model.js","tree_project.js","tree_data.js","outlets.js"].map(load));
const catalog=JSON.parse(readFileSync(join(base,"multiscale-catalog.json"),"utf8"));
const trees={};
for(const [type,spec] of Object.entries(treeDefaults)){
    const settings={...spec.blood,cfl:spec.cfl,hr:60/spec.period};
    const node=arterialTree(type+"_1",0,0,settings,catalog,type);
    const {workspace,trials}=treeExample(node);
    trees[type]={title:modules[type],settings:workspace.settings,config:node.params.config,trial:trials[0]};
    if(spec.dcMatch)trees[type].dcMatch=spec.dcMatch;
}
writeFileSync(join(engine,"native-trees.json"),JSON.stringify({trees,outlets}));

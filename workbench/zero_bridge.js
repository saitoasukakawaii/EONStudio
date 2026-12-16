import {parameters,candidate} from "./zero_math.js";
import {popout} from "./popout.js";

export function bindZeroStudy({read,apply}){
    const windows=new Map();
    window.studioZeroStudy=mode=>{
        const active=windows.get(mode);
        if(active&&!active.closed){active.focus();return;}
        popout(mode,child=>{
            windows.set(mode,child);
            child.addEventListener("pagehide",()=>windows.delete(mode),{once:true});
            return {
                read:()=>structuredClone(read()),
                current(config){
                    try{return JSON.stringify(read())===JSON.stringify(config);}
                    catch{return false;}
                },
                commit(config,params,x,defaults){
                    if(!this.current(config))throw Error("画布已变化，请读取新基线后重新分析");
                    const fields=parameters(config,defaults);
                    const checked=params.map(p=>{
                        const field=fields.find(q=>q.index===p.index&&q.key===p.key);
                        if(!field)throw Error("参数已失效");
                        return {...field,low:p.low,high:p.high};
                    });
                    apply(candidate(config,checked,x));
                }
            };
        });
    };
}

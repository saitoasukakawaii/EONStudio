import sys,json
from cal_fit import read,save
from calibrate_gas import pump
from scipy.optimize import brentq
from pathlib import Path

def select(out):
    t=json.loads((out/'tissue.json').read_bytes())
    gas=json.loads((out/'gas.json').read_bytes())['calibrated']
    eta=round(t['transmission'],6)
    ct=round(t['tissue_compliance_ml_mmhg'],6)
    bladder=dict(gas,tissue_compliance_ml_mmhg=ct)
    base=dict(C_AO_ml_mmhg=.938445,Rdist_factor=1.072067,transmission=eta,bladder=bladder)
    # Estimate the nominal pressure required for SBP+60 at high compression.
    target=read(out/'fig6c_markers.csv')[0,0]+60
    v100,n=gas["sheath_expansion_100_ml"],gas["sheath_exponent"]
    command=brentq(lambda c:pump(c,v100,n,ct)-pump(target,v100,n,ct)-5.8*eta*(1+target/760),target,target+40)
    pulse=dict(bladder,peak_mmhg=round(command,3))
    settings={f'cal{k}':dict(k=k,eta=eta,extra=bladder) for k in (12,8,4,2)}
    settings.update({f'calpulse{k}':dict(k=k,protocol='pulse',eta=eta,extra=pulse) for k in (4,8)})
    settings['calhalf4']=dict(k=4,eta=eta,extra=bladder,step=.00125)
    return base,settings
if __name__=="__main__":
    out=Path(sys.argv[1])
    defaults,settings=select(out)
    save(Path(sys.argv[2]),defaults)
    save(Path(sys.argv[3]),settings)
    print(defaults,settings['calpulse4'])


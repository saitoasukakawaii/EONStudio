"""Fit sheath expansion on 14 digitized Figure 3 markers and test on seven others."""
import sys,json,csv
from pathlib import Path
import numpy as np
from scipy.optimize import least_squares,brentq

def gas(v100,n):
    return dict(sheath_expansion_100_ml=float(v100),sheath_exponent=float(n))
def basefit():
    return gas(1337.7*np.expm1(4.*np.log1p((100/2.121e8)**.25)),4.)
def pump(p,v100,n,ct=0):
    return (1337.7*np.expm1(n*np.log1p(np.expm1(np.log1p(v100/1337.7)/n)*(p/100.)**(1/n)))+ct*p)*(1+p/760)+131.1*p/760
def predict(air,theta):
    return np.array([brentq(lambda p:pump(p,*theta)-v,0.,5000.) for v in air])
def rmse(x):return float(np.mean(np.square(x))**.5)
def calibrate(out):
    m=np.loadtxt(out/'fig3_data.csv',delimiter=',',skiprows=1)
    v,p=m.T
    # Reserve every third marker including the second one before fitting.
    train=np.arange(len(p))%3!=1
    init=np.array(list(basefit().values()))
    opt=least_squares(lambda x:predict(v[train],x)-p[train],init,bounds=([50.,1.],[300.,10.]),xtol=1e-12,ftol=1e-12)
    if not opt.success:raise RuntimeError(opt.message)
    before=predict(v,init);after=predict(v,opt.x)
    curve=np.loadtxt(out/'fig3_curve.csv',delimiter=',',skiprows=1)
    dims=np.linalg.svd(opt.jac*opt.x,compute_uv=False)
    result=dict(original=basefit(),calibrated=gas(*opt.x),condition_dimless=float(dims[0]/dims[-1]),
        original_holdout_rmse=rmse((before-p)[~train]),calibrated_holdout_rmse=rmse((after-p)[~train]),
        original_training_rmse=rmse((before-p)[train]),calibrated_training_rmse=rmse((after-p)[train]),
        fig3_published_curve_rmse=rmse(predict(curve[:,0],init)-curve[:,1]))
    np.savetxt(out/'fig3_fit.csv',np.column_stack([v,p,before,after,train]),fmt='%.10g',delimiter=',',comments='',
      header='injected_ml,digitized_mmhg,original_mmhg,calibrated_mmhg,training')
    (out/'gas.json').write_text(json.dumps(result,indent=2))
    return result
if __name__=="__main__":print(calibrate(Path(sys.argv[1])))

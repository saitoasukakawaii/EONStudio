"""Gas balance and selection of the nominal command for a given measured pressure."""
import math
import numpy as np
from scipy.optimize import brentq
def tissue(p,g):
    c=g['tissue_compliance_ml_mmhg']
    if 'tissue_width_mmhg' not in g:return c*p
    w=g['tissue_width_mmhg']
    h=g['tissue_half_pressure_mmhg']
    return c*w*(np.logaddexp(0,h/w)-np.logaddexp(0,(h-p)/w))
def air(p,g,dv=0.):
    c=g['sheath_expansion_100_ml'];n=g['sheath_exponent']
    a=math.expm1(math.log1p(c/1337.7)/n)
    d=1337.7*np.expm1(n*np.log1p(a*(p/100.)**(1/n)))
    return (d+tissue(p,g)-dv)*(1+p/760)+131.1*p/760
def command(p,g,dv):
    return round(brentq(lambda u:air(u,g)-air(p,g,dv),0,350),5)


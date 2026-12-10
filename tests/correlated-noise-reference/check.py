"""Independent P-0015 Gaussian quadrature and seeded AR(1) simulation."""
import hashlib
import json
import math
import platform
import sys
from pathlib import Path
import numpy as np
import scipy
from scipy.special import ndtr, ndtri, roots_legendre

MASK=(1<<64)-1
def normals(delay,history):
    state=int.from_bytes(hashlib.sha256(f'P-0012|{delay}|{history}'.encode()).digest()[:8],'little')
    def uniform():
        nonlocal state
        state=(state+0x9E3779B97F4A7C15)&MASK
        x=state; x=((x^(x>>30))*0xBF58476D1CE4E5B9)&MASK; x=((x^(x>>27))*0x94D049BB133111EB)&MASK
        return (((x^(x>>31))>>12)+0.5)/2**52
    return [math.sqrt(-2*math.log(uniform()))*math.cos(2*math.pi*uniform()) for _ in range(delay)]

def markov(delay,rho,b,order):
    nodes,weights=roots_legendre(order)
    x=nodes*b; weights=weights*b
    p=np.exp(-x*x/2)/math.sqrt(2*math.pi)
    sigma=math.sqrt(1-rho*rho)
    transition=np.exp(-((x[:,None]-rho*x[None,:])/sigma)**2/2)/(math.sqrt(2*math.pi)*sigma)
    for _ in range(delay-1): p=transition @ (p*weights)
    return float(1-np.dot(p,weights))

cases=[]
for delay in (8,16,32):
    k=float(ndtri((1+0.99**(1/delay))/2))
    z=np.array([normals(delay,i) for i in range(8192)])
    for rho in (-0.9,-0.5,0,0.5,0.9):
        x=np.empty_like(z); x[:,0]=z[:,0]
        for t in range(1,delay): x[:,t]=rho*x[:,t-1]+math.sqrt(1-rho*rho)*z[:,t]
        for rule,threshold in [('fixed',0.5),('multiple-look',max(0.5,0.25*k))]:
            crossing=np.abs(x)*0.25>=threshold
            yes=crossing.any(axis=1); tick=np.argmax(crossing,axis=1)
            decisions=[[int(i),int(tick[i]),1 if x[i,tick[i]]>0 else -1] for i in range(64) if yes[i]]
            encoded=np.zeros(len(yes),dtype=np.uint8)
            row=np.flatnonzero(yes)
            encoded[row]=2*(tick[row]+1)+(x[row,tick[row]]>0)
            p64=markov(delay,rho,threshold/0.25,64); p128=markov(delay,rho,threshold/0.25,128)
            assert abs(p64-p128)<=1e-8
            iid=float(-math.expm1(delay*math.log1p(-2*float(ndtr(-threshold/0.25)))))
            if rho==0: assert abs(p128-iid)<=1e-8
            cases.append(dict(delay=delay,rho=rho,rule=rule,threshold=threshold,markov64=p64,markov128=p128,iid=iid,early_count=int(yes.sum()),first64_early=decisions,decisions_sha256=hashlib.sha256(encoded.tobytes()).hexdigest()))
for c in cases:
    opposite=next(x for x in cases if x['delay']==c['delay'] and x['rule']==c['rule'] and x['rho']==-c['rho'])
    assert abs(c['markov128']-opposite['markov128'])<=1e-8
out=dict(protocol='P-0015',python=platform.python_version(),numpy=np.__version__,scipy=scipy.__version__,cases=cases)
if len(sys.argv)==1:
    Path('sources/P-0015-reference.json').write_text(json.dumps(out,indent=2,allow_nan=False)+'\n',encoding='utf-8')
else:
    actual=json.loads(Path(sys.argv[1]).read_text(encoding='utf-8'))
    assert len(actual['conditions'])==30
    oracle={(c['delay'],c['rho'],c['rule']):c for c in cases}
    maxima={'markov':0.0,'iid':0.0,'threshold':0.0}
    for c in actual['conditions']:
        ref=oracle[(c['delay'],c['rho'],c['thresholdRule'])]
        assert c['alarmCount']==ref['early_count'] and c['decisionsSha256']==ref['decisions_sha256']
        assert [[x['history'],x['tick'],x['sign']] for x in c['first64']]==ref['first64_early']
        for label,a,b in [('markov',c['markovProbability'],ref['markov128']),('iid',c['iidProbability'],ref['iid']),('threshold',c['threshold'],ref['threshold'])]:
            maxima[label]=max(maxima[label],abs(a-b)); assert abs(a-b)<1e-8
        assert c['quadratureConverged'] and c['rhoSymmetryPassed'] and c['iidLimitPassed']
    print('PASS: all 30 counts, first64 decisions, complete decision digests and probabilities; maximum differences',maxima)

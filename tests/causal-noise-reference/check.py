"""Independent P-0012 normal-tail and first-64 early-decision oracle."""
import hashlib
import json
import math
import platform
import sys
from pathlib import Path
import scipy
from scipy.special import ndtr, ndtri

MASK = (1 << 64) - 1
def stream(d, i):
    state = int.from_bytes(hashlib.sha256(f'P-0012|{d}|{i}'.encode('utf-8')).digest()[:8], 'little')
    while True:
        state = (state + 0x9E3779B97F4A7C15) & MASK
        v = state
        v = ((v ^ (v >> 30)) * 0xBF58476D1CE4E5B9) & MASK
        v = ((v ^ (v >> 27)) * 0x94D049BB133111EB) & MASK
        yield (v ^ (v >> 31)) & MASK

def noise(d, i):
    g = stream(d, i)
    for _ in range(d):
        a = ((next(g) >> 12) + 0.5) / (1 << 52)
        b = ((next(g) >> 12) + 0.5) / (1 << 52)
        yield math.sqrt(-2 * math.log(a)) * math.cos(2 * math.pi * b)

def make():
    conditions = []
    for d in (8,16,32):
        k = float(ndtri((1 + 0.99**(1/d))/2))
        histories = [list(noise(d,i)) for i in range(64)]
        for s in (0,0.25,0.50):
            for rule in ('fixed','multiple-look'):
                threshold = 0.5 if rule == 'fixed' else max(0.5,s*k)
                p = 0.0 if s == 0 else float(-math.expm1(d * math.log1p(-2*float(ndtr(-threshold/s)))))
                decisions=[]
                for i, series in enumerate(histories):
                    for tick,n in enumerate(series):
                        if abs(s*n) >= threshold:
                            decisions.append(dict(history=i,tick=tick,sign=1 if n>0 else -1))
                            break
                conditions.append(dict(delay=d,sigma=s,rule=rule,k_d=k,threshold=threshold,early_probability=p,first_64_early_count=len(decisions),first_64_no_early_count=64-len(decisions),first_64_early=decisions))
    return dict(protocol='P-0012',scope='independent analytic normal tails and 64 seeded prearrival histories; simulation only',python=platform.python_version(),scipy=scipy.__version__,histories=64,conditions=conditions)

def compare(paths):
    reference = make()
    oracle = {(x['delay'],x['sigma'],x['rule']):x for x in reference['conditions']}
    runs = [json.loads(Path(p).read_text(encoding='utf-8')) for p in paths]
    assert len(runs) == 2 and runs[0]['workers'] != runs[1]['workers']
    assert runs[0]['conditions'] == runs[1]['conditions'], 'worker outputs differ'
    diffs = {'k':0.0, 'threshold':0.0, 'analyticProbability':0.0}
    for run in runs:
        assert len(run['conditions']) == 54
        keys = set()
        for c in run['conditions']:
            key = (c['delay'],c['sigma'],c['thresholdRule'])
            assert (key,c['arm']) not in keys
            keys.add((key,c['arm']))
            a = oracle[key]
            expected = [[v['history'],v['tick'],v['sign']] for v in a['first_64_early']]
            assert c['first64Early'] == expected, (key,c['arm'])
            for ck,rk in [('k','k_d'),('threshold','threshold'),('analyticProbability','early_probability')]:
                diff=abs(c[ck]-a[rk]); diffs[ck]=max(diffs[ck],diff)
                assert diff <= 1e-9, (key,ck,diff)
    for path in paths:
        print(path, hashlib.sha256(Path(path).read_bytes()).hexdigest())
    print('PASS: worker equality and 54 condition first-64 decisions; maximum absolute errors',diffs)

if __name__ == '__main__':
    if len(sys.argv) > 1:
        assert len(sys.argv) == 3, 'supply worker-1 and worker-16 JSON files'
        compare(sys.argv[1:])
    else:
        output=Path('sources/P-0012-normal-reference.json')
        output.write_text(json.dumps(make(),indent=2,allow_nan=False)+'\n',encoding='utf-8')

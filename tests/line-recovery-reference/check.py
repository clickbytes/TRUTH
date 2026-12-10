"""Independent P-0014 NumPy reference, using the frozen public spectrum."""
import hashlib
import json
import math
import platform
import csv
import gzip
import io
import sys
from pathlib import Path
import numpy as np

SOURCE=Path('results/P-0009/spectrum.json')
expected='a7a6b21c375dd5c8f295a8971bcd835572f696ba2af0e51cb7077e64bb48634b'
blob=SOURCE.read_bytes().replace(b'\r\n',b'\n')
assert hashlib.sha256(blob).hexdigest()==expected
rows=json.loads(blob)['channels']
chosen=[r for r in rows if 6578.75-1e-8 <= r['wavelengthAngstromAir'] <= 6591.25+1e-8]
assert len(chosen)==11
waves=np.array([r['wavelengthAngstromAir'] for r in chosen],dtype=float)
variance=np.array([r['summedVariance'] for r in chosen],dtype=float)
assert np.allclose(waves,6578.75+1.25*np.arange(11),rtol=0,atol=1e-8)
assert np.isfinite(variance).all() and (variance>0).all()
diff_var=2*variance
def normal(i,j,e):
    raw=hashlib.sha256(f'P-0014|{i}|{j}|{e}'.encode()).digest()
    a=((int.from_bytes(raw[:8],'little')>>12)+0.5)/2**52
    b=((int.from_bytes(raw[8:16],'little')>>12)+0.5)/2**52
    return math.sqrt(-2*math.log(a))*math.cos(2*math.pi*b)
noise=np.array([[math.sqrt(variance[j])*(normal(i,j,1)-normal(i,j,0)) for j in range(11)] for i in range(1024)])
offsets=np.array(sorted((i/20 for i in range(-25,26)),key=lambda x:(abs(x),x)))
def shape(d):
    v=np.exp(-4*math.log(2)*((waves-(6585+d))/2.5)**2)
    return v/v.sum()
templates=np.array([shape(d) for d in offsets])
def fit(y,w):
    denom=np.sum(w*templates**2,axis=1)
    amp=np.maximum(0,(y @ (w*templates).T)/denom)
    improvement=amp**2*denom
    best=np.argmax(improvement,axis=1)
    amplitude=amp[np.arange(len(y)),best]
    g=templates[best]
    err=np.sqrt(np.sum((w*g)**2*diff_var,axis=1))/np.sum(w*g*g,axis=1)
    return offsets[best], amplitude, amplitude/err
cases=[]
for d,snr in [(d,s) for d in (-0.45,0,0.45) for s in (3,6,12)]+[(None,0)]:
    g=shape(d or 0)
    amplitude=0.0 if d is None else float(snr/np.sqrt(np.sum(g*g/diff_var)))
    data=noise+amplitude*g
    fits={key:fit(data,w) for key,w in [('equal',np.ones(11)),('weighted',1/diff_var)]}
    result=dict(displacement=d,snr=snr,injected_amplitude=amplitude,methods={})
    for key,(location,amp,score) in fits.items():
        summary=dict(detections=int(np.count_nonzero(score>=4)),first16=[dict(history=i,displacement=float(location[i]),amplitude=float(amp[i]),score=float(score[i]),detected=bool(score[i]>=4)) for i in range(16)])
        if d is not None:
            err=location-d
            summary.update(bias=float(np.mean(err)),rmse=float(np.sqrt(np.mean(err**2))))
        result['methods'][key]=summary
    if d is not None:
        delta=(fits['weighted'][0]-d)**2-(fits['equal'][0]-d)**2
        result['fixed_midpoint_rmse']=abs(d)
        result['paired_squared_error_difference']=float(np.mean(delta))
        result['paired_squared_error_standard_error']=float(np.std(delta,ddof=1)/math.sqrt(1024))
    cases.append(result)
out=dict(protocol='P-0014',source_lf_sha256=expected,python=platform.python_version(),numpy=np.__version__,histories=1024,window_angstrom=waves.tolist(),difference_variances=diff_var.tolist(),cases=cases)
if len(sys.argv)==1:
    Path('sources/P-0014-reference.json').write_text(json.dumps(out,indent=2,allow_nan=False)+'\n',encoding='utf-8')
else:
    assert len(sys.argv)==3, 'supply worker1 and worker16 output directories'
    summaries=[json.loads((Path(p)/'summary.json').read_text(encoding='utf-8')) for p in sys.argv[1:]]
    assert summaries[0]==summaries[1], 'serial/parallel summaries differ'
    bodies=[gzip.decompress((Path(p)/'trials.csv.gz').read_bytes()) for p in sys.argv[1:]]
    assert bodies[0]==bodies[1], 'serial/parallel trial CSV differs'
    body_sha=hashlib.sha256(bodies[0]).hexdigest()
    assert body_sha==summaries[0]['uncompressedCsvSha256']=='1b87d7cb245cdc9b7fe7083d05facfd0ab2181f01861bfd26aae980a9dfb56fe'
    table=list(csv.DictReader(io.StringIO(bodies[0].decode('utf-8'))))
    assert len(table)==10240
    oracle={(r['displacement'],r['snr']):r for r in cases}
    discrepancies=[]
    def close(a,b,tag):
        delta=abs(a-b)
        discrepancies.append(delta)
        assert delta<=1e-8+1e-10*abs(a), (tag,a,b,delta)
    z=1.959963984540054
    for c in summaries[0]['cases']:
        ref=oracle[(c['trueOffset'],c['snr'])]
        assert c['histories']==1024
        for key in ('equal','weighted'):
            a,b=ref['methods'][key],c[key]
            assert a['detections']==b['detections']
            p=a['detections']/1024
            den=1+z*z/1024
            mid=(p+z*z/(2*1024))/den
            half=z*math.sqrt(p*(1-p)/1024+z*z/(4*1024**2))/den
            close(max(0,mid-half),b['wilson95'][0],(key,'wilson lower'))
            close(min(1,mid+half),b['wilson95'][1],(key,'wilson upper'))
            if c['trueOffset'] is None:
                assert b['biasAngstrom'] is None and b['rmseAngstrom'] is None
            else:
                close(a['bias'],b['biasAngstrom'],(key,'bias'))
                close(a['rmse'],b['rmseAngstrom'],(key,'rmse'))
        if c['trueOffset'] is not None:
            close(ref['fixed_midpoint_rmse'],c['midpointRmse'],'midpoint')
            close(ref['paired_squared_error_difference'],c['pairedMeanSquaredErrorDifference'],'paired mean')
            close(ref['paired_squared_error_standard_error'],c['pairedMonteCarloSe'],'paired se')
        rows=[r for r in table if int(r['case'])==c['caseIndex'] and int(r['history'])<16]
        assert len(rows)==16
        for row in rows:
            i=int(row['history'])
            for key in ('equal','weighted'):
                a=ref['methods'][key]['first16'][i]
                close(a['displacement'],float(row[key+'Center']),(key,i,'center'))
                assert round(20*a['displacement']) == round(20*float(row[key+'Center'])), (key,i,'grid index')
                close(a['amplitude'],float(row[key+'Amplitude']),(key,i,'amplitude'))
                close(a['score'],float(row[key+'Score']),(key,i,'score'))
                assert a['detected']==(float(row[key+'Score'])>=4)
    print('PASS: identical worker summaries and 10240 trial rows; all first16 decisions and aggregate statistics match')
    print('uncompressed CSV SHA-256',body_sha,'maximum absolute numerical difference',max(discrepancies))

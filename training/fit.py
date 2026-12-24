"""Train separate heads on immutable PrintGuard embeddings. No printer or private data access."""
import hashlib,json,os,pathlib
os.environ['OPENBLAS_NUM_THREADS']='1'
import numpy as np
folder=pathlib.Path(__file__).resolve().parents[1]/'.build'/'training13'
pipeline='p90-v1'
def unit(x):
    return x/np.maximum(1.e-8,np.linalg.norm(x,axis=1,keepdims=True))
def fit(x,y,num):
    # Balanced least squares on normalized features. Grouped cross-validation
    # selects regularization without inspecting the held-out camera profiles.
    w=np.sqrt(len(y)/(4*np.bincount(y)[y]))[:,None]
    means=unit(np.stack([x[y==k].mean(0) for k in range(4)]))
    u=np.c_[x,np.ones(len(x))]*w
    coef=u.T@np.linalg.solve(u@u.T+num*np.eye(len(u)),np.eye(4)[y]*w)
    return means,coef
def predict(x,m,coef):
    scores=np.c_[x,np.ones(len(x))]@coef
    order=np.sort(scores,axis=1)
    result=np.argmax(scores,axis=1)
    gap=order[:,-1]-order[:,-2]
    known=np.max(x@m.T,axis=1)
    return result,gap,known
def run():
    manifest=(folder/'frames.json').read_bytes()
    data=json.loads(manifest)
    info=json.loads((folder/f'features-{pipeline}.json').read_bytes())
    raw=(folder/f'features-{pipeline}.bin').read_bytes()
    for key,buf in [('manifest',manifest),('features',raw)]:
        if info['pipeline']!=pipeline or hashlib.sha256(buf).hexdigest().upper()!=info[key]:
            raise ValueError('Regenerate features with --extract-heads')
    target=folder/f'heads-{pipeline}'
    target.mkdir(exist_ok=True)
    rows=list({r['sha']:r for r in data}.values())
    assert not {r['group'] for r in data if r['test']}.intersection(r['group'] for r in data if not r['test'])
    assert len(rows)==370 and sum(r['test'] for r in rows)==78
    assert not {r['sha'] for r in data if r['test']}.intersection(r['sha'] for r in data if not r['test'])
    y=np.repeat([[0,3,5,7].index(r['label']) for r in rows],2)
    features=np.frombuffer(raw,dtype='<f4').reshape(len(y),1600).astype('float64')
    groups=np.repeat([r['group'] for r in rows],2)
    train=np.repeat([not r['test'] for r in rows],2)
    for name,block in [('light',features[:,:1280]),('standard',features[:,1280:])]:
        x=unit(block)
        def validation(lam):
            output=np.full(len(y),-1)
            for fold in range(5):
                held=train & np.array([int(hashlib.sha256(g.encode()).hexdigest(),16)%5==fold for g in groups])
                learn=train & ~held
                if len(set(y[learn]))<4:continue
                centres,weights=fit(x[learn],y[learn],lam)
                output[held]=predict(x[held],centres,weights)[0]
            return np.mean([np.mean(output[(y==k)&train]==k) for k in range(3)])
        # The fourth class has just one unique source series in training.
        # Keep it an early-layer hint, never an independent control trigger.
        lam=max([.025,.1,.4,1.6],key=validation)
        centres,weights=fit(x[train],y[train],lam)
        nearest=(x[train]@centres.T).max(axis=1)
        cutoff=float(np.quantile(nearest,.025))
        result,gap,known=predict(x,centres,weights)
        outputs=dict(pipeline=pipeline,centres=centres.tolist(),weights=weights.T.tolist(),cutoff=cutoff)
        dest=target/f'{name}.json'
        dest.write_text(json.dumps(outputs,separators=(',',':')))
        print(name,'lambda',lam,'macro CV',round(validation(lam),4),'similarity floor',round(cutoff,3),'SHA',hashlib.sha256(dest.read_bytes()).hexdigest())
        for roi in [0,1]:
            test=(~train)&(np.arange(len(y))%2==roi)
            pred=np.where((gap>=.20)&(known>=cutoff),result,4)
            print('focus',roi,'test rows true class, columns predicted normal/spaghetti/under/first/unknown')
            print(np.array([np.bincount(pred[test&(y==k)],minlength=5) for k in range(4)]))
if __name__=='__main__':run()

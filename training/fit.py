"""Train separate heads on immutable PrintGuard embeddings. No printer or private data access."""
import hashlib,json,os,pathlib,time
os.environ['OPENBLAS_NUM_THREADS']='1'
import numpy as np
import onnxruntime as ort
from PIL import Image
repo=pathlib.Path(__file__).resolve().parents[1]
folder=repo/'.build'/'training13'
models=repo/'src'/'Models'
options=ort.SessionOptions()
options.intra_op_num_threads=2
options.inter_op_num_threads=1
options.add_session_config_entry('session.intra_op.allow_spinning','0')
data=json.loads((folder/'frames.json').read_text())
def crop(im,roi,size,resize):
    w,h=im.size
    if roi:
        x,y,u,v=int(w*.18),int(h*.26),int(w*.64),int(h*.65)
        im=im.crop((x,y,x+u,y+v))
        w,h=im.size
    im=im.resize((resize*w//min(w,h),resize*h//min(w,h)),Image.Resampling.BILINEAR)
    x,y=round((im.width-size)/2),round((im.height-size)/2)
    tensor=(np.asarray(im.crop((x,y,x+size,y+size)),dtype=np.float32)/255.-[.485,.456,.406])/[.229,.224,.225]
    return tensor.transpose(2,0,1)[None].astype('float32')
def extract():
    target=folder/'close'
    target.mkdir(exist_ok=True)
    nets=[(ort.InferenceSession(str(models/name/'model.onnx'),options,providers=['CPUExecutionProvider']),size,resize)
          for name,size,resize in [('light',256,293),('standard',224,256)]]
    for i,r in enumerate(data):
        dst=target/(r['sha']+'.npy')
        if dst.exists():continue
        filename=folder/'frames'/(r['sha']+'.png')
        if not filename.exists():continue
        assert hashlib.sha256(filename.read_bytes()).hexdigest()==r['sha']
        im=Image.open(filename).convert('RGB')
        results=[]
        x,y,w,h=max(r['boxes'],key=lambda box:box[2]*box[3])
        for scale in (1.45,2.1):
            size0=min(min(im.size),int(max(.15*im.width,scale*max(w*im.width,h*im.height))))
            left=max(0,min(im.width-size0,round(x*im.width-size0/2)))
            top=max(0,min(im.height-size0,round(y*im.height-size0/2)))
            patch=im.crop((left,top,left+size0,top+size0))
            results.append(np.concatenate([net.run(['embedding'],{'input':crop(patch,False,size,b)})[0][0] for net,size,b in nets]))
        np.save(dst,np.array(results))
        if i%50==0:print('features',i,flush=True)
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
    extract()
    rows=list({r['sha']:r for r in data}.values())
    assert not {r['group'] for r in data if r['test']}.intersection(r['group'] for r in data if not r['test'])
    assert len(rows)==370
    y=np.repeat([[0,3,5,7].index(r['label']) for r in rows],2)
    features=np.vstack([np.load(folder/'close'/(r['sha']+'.npy')) for r in rows]).astype('float64')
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
        outputs=dict(centres=centres.tolist(),weights=weights.T.tolist(),cutoff=cutoff)
        dest=models/name/'close.json'
        dest.write_text(json.dumps(outputs,separators=(',',':')))
        print(name,'lambda',lam,'similarity floor',round(cutoff,3),'SHA',hashlib.sha256(dest.read_bytes()).hexdigest())
        for roi in [0,1]:
            test=(~train)&(np.arange(len(y))%2==roi)
            pred=np.where((gap>=.20)&(known>=cutoff),result,4)
            print('focus',roi,'test rows true class, columns predicted normal/spaghetti/under/first/unknown')
            print(np.array([np.bincount(pred[test&(y==k)],minlength=5) for k in range(4)]))
if __name__=='__main__':run()

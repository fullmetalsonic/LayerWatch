"""Fetch a bounded subset of original SKZ frames, verifying Git LFS digests."""
import collections, concurrent.futures, hashlib, json, pathlib, random, subprocess, time, urllib.request, zipfile
ROOT=pathlib.Path(__file__).resolve().parents[1]/'.build'/'training13'
REV='ca192db90b68cd5df4f8a0adcd7dbb9c1b8699fa'
BASE='https://huggingface.co/datasets/DasKunststoffZentrumSKZ/Errors_Additive_Manufacturing_Plattform_Cam/resolve/'+REV+'/'
def select():
    data=collections.defaultdict(list)
    with zipfile.ZipFile(ROOT/'labels.zip') as z:
        for name in sorted(z.namelist()):
            if not name.endswith('.txt'): continue
            rows=[s.split() for s in z.read(name).splitlines() if s]
            tags=set(int(s[0]) for s in rows)
            defects=sorted(tags-{0,1,2})
            if not defects and 1 in tags: label=0
            elif defects in [[3],[5],[7]]: label=defects[0]
            else: continue
            boxes=[list(map(float,r[1:])) for r in rows if int(r[0])==(label or 1)]
            if not boxes or max(b[2]*b[3] for b in boxes)<.001:continue
            group=name.split('/')[-1].split('__')[0]
            data[label,group].append(dict(file=name.replace('labels/','images/').replace('.txt','.png'),group=group,label=label,boxes=boxes))
    rng=random.Random(131)
    rows=[]
    for (label,group),files in sorted(data.items()):
        rows.extend(rng.sample(files,min(len(files),{0:3,3:4,5:12,7:20}[label])))
    by_class=[[r['group'] for r in rows if r['label']==label] for label in [0,3,5,7]]
    groups=sorted(set(g for gs in by_class for g in gs))
    def error(split):
        return sum((.22-sum(g in split for g in gs)/len(gs))**2 for gs in by_class)
    targets=min((set(rng.sample(groups,round(len(groups)*.22))) for _ in range(3000)),key=error)
    git=['git','-C',str(ROOT/'skz.git')]
    assert subprocess.check_output(git+['rev-parse',REV+'^{commit}']).decode().strip()==REV
    packed=subprocess.check_output(git+['cat-file','--batch'],input=''.join(REV+':'+r['file']+'\n' for r in rows).encode())
    refs=[line[11:].decode() for line in packed.splitlines() if line.startswith(b'oid sha256:')]
    assert len(refs)==len(rows)
    for r,sha in zip(rows,refs):
        r['sha']=sha
        r['test']=r['group'] in targets
    return rows

def fetch(row):
    target=ROOT/'frames'/(row['sha']+'.png')
    if target.exists() and hashlib.sha256(target.read_bytes()).hexdigest()==row['sha']:return True
    for attempt in range(3):
        try:
            with urllib.request.urlopen(BASE+urllib.parse.quote(row['file']),timeout=35) as resp:
                buf=resp.read(8_000_000)
            if hashlib.sha256(buf).hexdigest()!=row['sha']: raise ValueError('digest')
            target.write_bytes(buf)
            return True
        except Exception as exc:
            if attempt==2:print('miss',type(exc).__name__,getattr(exc,'code',''),flush=True)
            else:time.sleep(2+attempt*5)
    return False
if __name__=='__main__':
    rows=select()
    print(collections.Counter((r['label'],r['test']) for r in rows),flush=True)
    (ROOT/'frames').mkdir(exist_ok=True)
    (ROOT/'frames.json').write_text(json.dumps(rows))
    with concurrent.futures.ThreadPoolExecutor(4) as pool:
        for i,ok in enumerate(pool.map(fetch,rows)):
            if i%40==0:print('checked',i+1,flush=True)

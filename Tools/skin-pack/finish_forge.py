# finishes the Forge skin: the inner line in the site's turquoise, sizes, the tab, the anvil
import json, sys, numpy as np
from PIL import Image
D=sys.argv[1]+'/'
# rows/columns of the bright line, read on the edge pieces
def fix(a):
    r,g,b,al=[a[...,i].astype(int) for i in range(4)]
    m=(al>40)&(g>105)&(g-r>25)&(b-r>10)
    return m
line={}
for k,ax in (('t',0),('b',0),('l',1),('r',1)):
    a=np.array(Image.open(D+f'frame_{k}.png')); v=a[:,0] if ax==0 else a[0]
    al=v[:,3].astype(int); idx=np.where(al>60)[0]
    inner=idx[-4:] if k in 'tl' else idx[:4]   # the frame's inner side
    g=v[:,1].astype(int); best=max(inner,key=lambda i:(g[i]-v[i,0].astype(int))*al[i]); line[k]=best
    print(k,idx.min(),idx.max(),'line',best,v[best])
def paint(a,k):
    c=line[k]
    for d,al,f in ((0,255,1.0),(1,235,.92),(-1,235,.8)):
        i=c+d
        s=a[i,:] if k in 'tb' else a[:,i]
        ok=(s[:,3]>60)&~((s[:,0].astype(int)-s[:,2]>25))     # not the copper
        ok&=(s[:,1].astype(int)>70)|(d==0)
        for ch,vv in enumerate((94,230,197)): s[ok,ch]=int(vv*f)
        s[ok,3]=np.maximum(s[ok,3],al)
for k in 'tblr':
    p=D+f'frame_{k}.png'; a=np.array(Image.open(p)); paint(a,k); Image.fromarray(a).save(p,optimize=True)
s=json.load(open(D+'skin.json',encoding='utf-8')); F=1.25
f=s['frame']; f['ppp']=round(f['ppp']*F,4)
for g in('overhang','corner'): f[g]={k:round(v*F,2) for k,v in f[g].items()}
f['band']=round(f['band']*F,2)
s['panel']={'width':330,'padding':[11,12,11,11]}
im=s['images']; im['onglet_ouvert']=dict(im['bouton_degats'])
a=Image.open('C:/dev/aion2-forge/public/img/brand/anvil.png').convert('RGBA'); a=a.crop(a.getbbox()); a=a.resize((170,round(170*a.height/a.width)),Image.LANCZOS); a.save(D+'enclume.png',optimize=True)
im['enclume']={'file':'enclume.png','w':34.0,'h':round(34*a.height/a.width,2)}
json.dump(s,open(D+'skin.json','w',encoding='utf-8',newline='\n'),indent=2,ensure_ascii=False)

# Independent reimplementation of VisiPics 1.31's signature and comparison, from the disassembly.
import numpy as np
def tdiv(a,b): return (np.abs(a)//b)*np.sign(a)
def normalise(rgb):
    """rgb: 50x50x3 uint8 (row, col, channel) -> contrast-stretched copy, rows (cols 4..45) then columns"""
    a=rgb.astype(np.int32).copy()
    for y in range(50):
        s=a[y,4:46]; lo,hi=s.min(),s.max()
        if hi-lo>10 and not(lo==0 and hi==255): a[y,4:46]=(s-lo)*255//(hi-lo)
    for x in range(50):
        s=a[:,x]; lo,hi=s.min(),s.max()
        if hi-lo>10 and not(lo==0 and hi==255): a[:,x]=(s-lo)*255//(hi-lo)
    return a.astype(np.uint8)
def features(a):
    p=a.reshape(-1,3).astype(np.int64); avg=p.sum(0)//2500
    k=p[:,0]|p[:,1]<<8|p[:,2]<<16
    v,c=np.unique(k,return_counts=True); m=int(v[c.argmax()])
    return avg,int(avg.sum()),(m&255,m>>8&255,m>>16&255)
def compare(a,b,bga,bgb,precision,white=True,coarse=False,rot=0):
    b2=b
    if rot==1: b2=np.stack([[b[49-x,y] for x in range(50)] for y in range(50)])
    if rot==2: b2=np.stack([[b[x,49-y] for x in range(50)] for y in range(50)])
    st=10 if coarse else 1
    A=a[::st,::st].astype(np.int32); B=b2[::st,::st].astype(np.int32)
    d=A-B; ad=np.abs(d)
    total=int(ad.sum()+(np.abs(d.sum(2))//3).sum())
    bad=int((ad>=precision).any(2).sum())
    bg=0
    if white:
        ba=np.array(bga); bb=np.array(bgb)
        # strict lower bound, strict upper bound
        bg=int(((np.abs(A-ba)<precision)&(np.abs(B-bb)<precision)).all(2).sum())//2
    den=(25500 if coarse else 2550000)-1020*bg
    return total/den, int(np.rint(bad*2500/(2500-bg)))
def params(slider):
    f=lambda lo,mid,hi:int(lo+(mid-lo)*slider/4) if slider<=4 else int(mid+(hi-mid)*(slider-4)/4)
    return f(5,27,100)/400, f(10,50,75), f(20,150,875)
def match(a,b,fa,fb,slider,rotations=False):
    sens,prec,tol=params(slider)
    if abs(fa[1]-fb[1])>=prec or (np.abs(fa[0]-fb[0])>=prec//3).any(): return False
    for r in ((0,1,2) if rotations else (0,)):
        s,n=compare(a,b,fa[2],fb[2],prec+8,coarse=True,rot=r)
        if s<=sens+.025 and n<=(tol+40)//9:
            s,n=compare(a,b,fa[2],fb[2],prec,rot=r)
            if s<=sens and n<=tol: return True
    return False

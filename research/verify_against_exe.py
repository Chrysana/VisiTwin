# Runs the signature and comparison code inside VisiPics.exe in an emulator and checks that visipics_original.py gives the same results.
# Needs: pip install unicorn pefile numpy.   Usage: python verify_against_exe.py <path to your own copy of VisiPics.exe>
import sys,struct,pefile,numpy as np
from unicorn import *; from unicorn.x86_const import *
import visipics_original as V
p=pefile.PE(sys.argv[1]); img=p.get_memory_mapped_image()
mu=Uc(UC_ARCH_X86,UC_MODE_32); mu.mem_map(0x400000,(len(img)+0x1fff)&~0xfff); mu.mem_write(0x400000,bytes(img))
mu.mem_map(0x10000000,0x100000); mu.mem_map(0x20000000,0x40000)
TOP=0x20020000; DM=0x10000000; LIST=0x10010000; ARR=0x10012000; P1=0x10020000; P2=0x10024000; OUT=0x10030000; PTR=0x10011000
w=lambda a,*v: mu.mem_write(a,struct.pack('<%dI'%len(v),*[x&0xffffffff for x in v]))
g=struct.unpack('<I',mu.mem_read(0x4afe24,4))[0]; w(g,DM)          # global -> data module
w(DM+0x10c,LIST); w(LIST,0,ARR,2500,2500)                          # TList of pointers to the 2500 packed colours
for i in range(2500): w(ARR+4*i,DM+0x110+4*i)
def call(fn,eax=0,edx=0,ecx=0,stack=()):
    sp=TOP-0x100; w(sp,0x40f000,*stack)
    for r,v in((UC_X86_REG_EAX,eax),(UC_X86_REG_EDX,edx),(UC_X86_REG_ECX,ecx),(UC_X86_REG_ESP,sp)): mu.reg_write(r,v)
    mu.reg_write(UC_X86_REG_FPCW,0x1372); mu.emu_start(fn,0x40f000)
def putpic(a,rgb):
    mu.mem_write(a,b'\0'*0x1d9c)
    for c,o in enumerate((0x4f,0xa13,0x13d7)): mu.mem_write(a+o,rgb[:,:,c].tobytes())
def getpic(a): return np.stack([np.frombuffer(bytes(mu.mem_read(a+o,2500)),np.uint8).reshape(50,50) for o in(0x4f,0xa13,0x13d7)],2)
rng=np.random.default_rng(0)
def pic(kind):
    y,x=np.mgrid[0:50,0:50]
    if kind==0: return rng.integers(0,256,(50,50,3),np.uint8)
    b=np.stack([128+100*np.sin(x/rng.uniform(3,15)+rng.uniform(0,6))*np.cos(y/rng.uniform(3,15)) for _ in range(3)],2)
    if kind==2: b[:, :15]=250; b[:,40:]=250
    if kind==3: b=b*.2+60
    return np.clip(b,0,255).astype(np.uint8)
bad=nn=0
for t in range(40):
    a=pic(t%4); b=np.clip(a+rng.normal(0,rng.choice([2,10,40]),a.shape),0,255).astype(np.uint8)
    if t%3==0: b[10:25,10:30]=rng.integers(0,256,3)
    F=[]; N=[]
    for ptr,im in((P1,a),(P2,b)):
        putpic(ptr,im); call(0x4981cc,eax=ptr); e=getpic(ptr); m=V.normalise(im); f=V.features(m)
        avg=np.frombuffer(bytes(mu.mem_read(ptr+0x46,3)),np.uint8); s=struct.unpack('<h',mu.mem_read(ptr+0x4a,2))[0]; bg=tuple(mu.mem_read(ptr+0x4c,3))
        nn+=1
        if (e!=m).any() or (avg!=f[0]).any() or s!=f[1] or bg!=f[2]: bad+=1; print('signature mismatch',t,(e!=m).sum(),avg,f[0],s,f[1],bg,f[2])
        N.append(m); F.append((f[0],f[1],bg))
    for prec in (10,50,75):
      for coarse in (0,1):
        for rot in (0,1,2):
          for white in (0,1):
            call(0x497908,edx=P1,ecx=P2,stack=(OUT,rot,coarse,white,prec))   # last pushed is nearest the return address
            s,n=struct.unpack('<di',mu.mem_read(OUT,12)); s2,n2=V.compare(N[0],N[1],F[0][2],F[1][2],prec,bool(white),bool(coarse),rot); nn+=1
            if abs(s-s2)>1e-12 or n!=n2: bad+=1; print('compare mismatch',t,prec,coarse,rot,white,(s,n),(s2,n2)) if bad<12 else None
print('checks',nn,'mismatches',bad); print('slider -> (sensitivity, precision, tolerance)',[V.params(i) for i in range(9)])

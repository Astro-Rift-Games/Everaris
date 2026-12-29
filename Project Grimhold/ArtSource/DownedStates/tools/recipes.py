"""Downed animation recipes (data) and a reference renderer.

Every frame is a list of parts per module. A part is the shipped stance sprite of one facing (`src`), optionally limited to a
column range (one leg), with interior rows/columns removed (squash), turned clockwise by a multiple of 90 degrees (lossless)
and moved by whole pixels. Nothing is drawn, scaled or interpolated, and the same part is applied to the Base module and to
the Set part that dresses it, so equipment stays registered.

S, N, SE and NE are authored; SW and NW are the mirrored plan applied to the shipped SW/NW sprites.
Run this file to write downed_recipes.json, which build.lua renders inside Aseprite. verify.py uses render() from here as an
independent check of the exported sheets.
"""
import copy
import json
import os
from functools import lru_cache
from PIL import Image
HERE=os.path.dirname(os.path.abspath(__file__))
ROOT=os.path.normpath(os.path.join(HERE,"..","..",".."))   # Unity project
C=ROOT+"/Assets/Art/Character"
M=["Legs","Body","LeftHand","Head","RightHand"]
SK={"Base":None,"ArcaneMage":("Trousers","Garb","LeftGlove","Hat","RightGlove"),"ArmyRanger":("Trousers","Armor","LeftGlove","Hat","RightGlove"),"FireMage":("Trousers","Garb","LeftGlove","Hood","RightGlove"),"ForestRanger":("Trousers","LeatherArmor","LeftGlove","Hood","RightGlove"),"HeavyArmor":("LegPlate","Breastplate","LeftGauntlet","Helmet","RightGauntlet"),"LightArmor":("ChainMailTrousers","ChainMailArmor","LeftGlove","OpenSallet","RightGlove")}
@lru_cache(None)
def stance(s,m,d):
    if s=="Base": return Image.open(f"{C}/{m}/Directions/Player-{m}-{d}.png").convert("RGBA")
    p=SK[s][M.index(m)]
    return Image.open(f"{C}/Sets/Sets/{s}/Idle/Set-{s}-{p}-Idle-{d}-Sheet.png").convert("RGBA").crop((0,0,96,96))
def xform(im,p):
    x0,x1=p.get("cols",(0,95))
    o=Image.new("RGBA",(96,96)); o.paste(im.crop((x0,0,x1+1,96)),(x0,0)); im=o
    for r in sorted(p.get("cutRows",[])):   # content above moves down
        o=Image.new("RGBA",(96,96)); o.paste(im.crop((0,r+1,96,96)),(0,r+1)); o.paste(im.crop((0,0,96,r)),(0,1)); im=o
    for c in sorted(p.get("cutCols",[])):   # content on the left moves right
        o=Image.new("RGBA",(96,96)); o.paste(im.crop((c+1,0,96,96)),(c+1,0)); o.paste(im.crop((0,0,c,96)),(1,0)); im=o
    r=p.get("rot",0)
    if r: im=im.transpose({90:Image.ROTATE_270,180:Image.ROTATE_180,270:Image.ROTATE_90}[r])  # clockwise
    return im
def part(m,d,pos,**k):
    """pos = top-left of the Base bbox after the transform"""
    p=dict(src=d,**k); b=xform(stance("Base",m,d),p).getbbox()
    p["dx"]=pos[0]-b[0]; p["dy"]=pos[1]-b[1]; return p
def render(fr,s):
    out={}
    for m in M:
        l=Image.new("RGBA",(96,96))
        for p in fr[m]:
            t=xform(stance(s,m,p["src"]),p); o=Image.new("RGBA",(96,96)); o.paste(t,(p["dx"],p["dy"])); l.alpha_composite(o)
        out[m]=l
    return out
def comp(fr,s):
    im=Image.new("RGBA",(96,96)); b=render(fr,"Base"); t=render(fr,s) if s!="Base" else None
    for m in M:
        im.alpha_composite(b[m])
        if t: im.alpha_composite(t[m])
    return im
MD={"SE":"SW","NE":"NW","S":"S","N":"N"}
def mirror(fr):
    o={}
    for m in M:
        sm={"LeftHand":"RightHand","RightHand":"LeftHand"}.get(m,m)
        L=[]
        for p in fr[sm]:
            q=dict(p,src=MD[p["src"]],dx=-p["dx"]-(len(p.get("cutCols",[])) if p.get("rot",0)==0 else 0))
            if p.get("rot"): q["rot"]=360-p["rot"]
            if "cols" in p: q["cols"]=(95-p["cols"][1],95-p["cols"][0])
            if "cutCols" in p:
                n=len(p["cutCols"]); q["cutCols"]=[95-c for c in p["cutCols"]]
                if p.get("rot")==90: q["dy"]=p["dy"]+n   # refined and checked by the 0 px mirror test
            L.append(q)
        o[m]=L
    return o
L=(0,47);R=(48,95)
AUTH=["S","N","SE","NE"]; DIRS=["S","N","SE","NE","SW","NW"]
FWD={"S":(0,1),"N":(0,-1),"SE":(1,0),"NE":(1,0)}
def pose(d,legs,body,head,lh,rh):
    return dict(Legs=legs,Body=[body],Head=[head],LeftHand=[lh],RightHand=[rh])
def mv(fr,**k):
    """k: A,B = legs, Body, Head, L, R -> (dx,dy)"""
    f=copy.deepcopy(fr)
    for key,(dx,dy) in k.items():
        t={"A":("Legs",0),"B":("Legs",1),"Body":("Body",0),"Head":("Head",0),"L":("LeftHand",0),"R":("RightHand",0)}[key]
        p=f[t[0]][t[1]]; p["dx"]+=dx; p["dy"]+=dy
    return f
def stand(d,cutB=(),cutL=(),out=0,hand=0,sway=0,bodydy=0,headdy=0,splay=0):
    """upright pose: the shipped stance, squashed and moved by whole pixels"""
    dl=len(cutL)+bodydy; dh=dl+len(cutB)+headdy
    s=1 if d in("S","SE") else -1   # LeftHand is on screen right for S/SE
    a=dict(src=d,dx=-splay,dy=0,cols=L); b=dict(src=d,dx=splay,dy=0,cols=R)
    if cutL: a["cutRows"]=b["cutRows"]=list(cutL)
    bo=dict(src=d,dx=0,dy=dl)
    if cutB: bo["cutRows"]=list(cutB)
    return dict(Legs=[a,b],Body=[bo],Head=[dict(src=d,dx=sway,dy=dh)],
      LeftHand=[dict(src=d,dx=s*out,dy=hand)],RightHand=[dict(src=d,dx=-s*out,dy=hand)])
def legsrot(src,pos,rot,da=(0,0),db=(0,0)):
    w=part("Legs",src,pos,rot=rot)
    a=dict(w,cols=L,dx=w["dx"]+da[0],dy=w["dy"]+da[1]); b=dict(w,cols=R,dx=w["dx"]+db[0],dy=w["dy"]+db[1])
    return [a,b]
REST={
 "S":pose("S",legsrot("S",(44,40),180,(1,1),(-1,0)),part("Body","N",(42,43),rot=180),part("Head","S",(42,48)),part("LeftHand","S",(55,55)),part("RightHand","S",(37,53))),
 # N: the S pose turned upside down (y -> 100 - y) and seen from behind: head and hands lead up, torso and legs lie below
 "N":pose("N",[part("Legs","N",(41,56),cols=L),part("Legs","N",(50,55),cols=R)],part("Body","N",(42,49)),part("Head","N",(42,40)),part("LeftHand","N",(37,43)),part("RightHand","N",(55,41))),
 "SE":pose("SE",legsrot("NE",(38,51),90),part("Body","NE",(42,50),rot=90),part("Head","SE",(49,48)),part("LeftHand","SE",(61,50)),part("RightHand","SE",(60,57))),
 "NE":pose("NE",legsrot("NE",(39,52),90),part("Body","NE",(43,50),rot=90),part("Head","NE",(49,46)),part("LeftHand","NE",(61,46)),part("RightHand","NE",(60,54))),
}
BR={"S":[50],"N":[50],"SE":[49],"NE":[49]}      # repeated interior body rows (see Land)
BR2={"S":[50,51],"N":[50,51],"SE":[49,50],"NE":[49,50]}
LR={"S":[54],"N":[54],"SE":[54],"NE":[54]}
def enter(d):
    r=REST[d]; f0=stand(d)
    f1=stand(d,BR[d],(),1,1)
    sw={"S":1,"N":-1,"SE":1,"NE":1}[d]
    f2=stand(d,BR[d],LR[d],1,2,sway=sw,headdy=1,splay=1)
    f3=stand(d,BR2[d],LR[d],1,4,sway=sw,bodydy=2,headdy=1,splay=1)
    if d=="S":
        f4=mv(r,A=(0,4),B=(0,4),Body=(0,3),Head=(0,-2),L=(-1,0),R=(1,2))
        f5=mv(r,A=(0,-1),B=(0,-1),Body=(0,0),Head=(0,1),L=(2,0),R=(-2,1))
        f6=mv(r,A=(0,0),B=(0,0),Body=(0,0),Head=(0,-1),L=(1,0),R=(-1,0))
    elif d=="N":
        f4=mv(r,A=(0,-2),B=(0,-2),Body=(0,-1),Head=(0,2),L=(0,4),R=(0,6))
        f5=mv(r,A=(0,1),B=(0,1),Body=(0,0),Head=(0,-1),L=(-1,1),R=(1,1))
        f6=mv(r,A=(0,0),B=(0,0),Body=(0,0),Head=(0,1),L=(-1,0),R=(1,0))
    else:
        f4=mv(stand(d,(),LR[d],0,0,bodydy=2),Body=(1,0),Head=(4,4),A=(-1,0),B=(-2,0))
        h={"LeftHand":(58,53),"RightHand":(54,57)}
        for m,p in h.items(): f4[m]=[part(m,d,p)]
        if d=="NE": f4["Head"][0]["dy"]-=1
        f5=mv(r,A=(-1,0),B=(-1,0),Body=(0,0),Head=(1,1),L=(2,1),R=(2,0))
        f6=mv(r,A=(0,-1),B=(0,0),Body=(0,0),Head=(0,-1),L=(1,0),R=(1,0))
    return [f0,f1,f2,f3,f4,f5,f6,copy.deepcopy(r)]
def idle(d):
    r=REST[d]
    if d in("S","N"):
        ex=mv(r,Body=(0,1))
    else:
        ex=copy.deepcopy(r); b=r["Body"][0]
        q=part("Body","NE",(0,0),rot=90,cutCols=[47]); w=(42,51) if d=="SE" else (43,51)
        ex["Body"]=[part("Body","NE",w,rot=90,cutCols=[47])]
    lo=mv(ex,Head=(0,1)); tw=mv(lo,R=(0,-1)) if d!="N" else mv(lo,L=(0,-1))
    return [copy.deepcopy(r),mv(r,Body=(0,-1)),ex,lo,tw,mv(r,Head=(0,1))]
def move(d):
    r=REST[d]; fx,fy=FWD[d]; out=[]
    H=[0,1,2,1,0,-1,-1,-1]; lift=[0,1,0,0,0,0,0,1]
    bd=[0,0,1,1,0,0,1,1]; hd=[0,1,1,1,0,1,1,1]; up=[0,0,1,0,0,0,1,0]
    A=[0,0,0,1,1,0,0,1]; B=[0,0,1,1,0,0,0,1]
    sway=[0,1,1,0,0,-1,-1,0]
    for i in range(8):
        j=(i+4)%8; v=lambda a:(fx*a,fy*a)
        def h(k): x,y=v(H[k]); return (x,y-lift[k])
        s=sway[i] if fx==0 else 0
        hx,hy=v(hd[i]); bx,by=v(bd[i])
        out.append(mv(r,A=v(A[i]),B=v(B[i]),Body=(bx,by),Head=(hx+s,hy-up[i]),R=h(i),L=h(j)))
    return out
def recover(d):
    r=REST[d]; e=enter(d)
    if d=="S": p=mv(r,A=(0,3),B=(0,3),Body=(0,2),Head=(0,-2),L=(-1,1),R=(1,2))
    elif d=="N": p=mv(r,A=(0,-2),B=(0,-2),Body=(0,-1),Head=(0,2),L=(0,3),R=(0,5))
    else: p=e[4]
    return [copy.deepcopy(r),p,stand(d,BR2[d],LR[d],1,3,bodydy=1,splay=1),stand(d,BR[d],(),1,1),stand(d)]
CLIPS={"Downed_Enter":(enter,100,False),"Downed_Idle":(idle,200,True),"Downed_Move":(move,150,True),"Downed_Recover":(recover,100,False)}
def plans(c):
    o={d:CLIPS[c][0](d) for d in AUTH}
    o["SW"]=[mirror(f) for f in o["SE"]]; o["NW"]=[mirror(f) for f in o["NE"]]
    return o


def write_json(path=os.path.join(HERE,"downed_recipes.json")):
    data={c:dict(durationMs=v[1],loop=v[2],frames=plans(c)) for c,v in CLIPS.items()}
    with open(path,"w",encoding="utf-8",newline="\n") as f: json.dump(data,f,separators=(",",":"),sort_keys=True); f.write("\n")
if __name__=="__main__": write_json()

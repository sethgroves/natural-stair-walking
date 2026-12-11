import csv,sys
R=list(csv.DictReader(open(sys.argv[1]))); F=lambda x,k: float(x[k])
for S in "LR":
  runs=[];cur=None
  for x in R:
    ok=x["section"]=="stairs" and x[S+"_planted"]=="1" and min(F(x,S+"_heel_gap"),F(x,S+"_toe_gap"))>0.02
    f=int(x["frame"])
    if ok:
      g=min(F(x,S+"_heel_gap"),F(x,S+"_toe_gap"))
      if cur and cur[1]==f-1: cur[1]=f; cur[2]=max(cur[2],g)
      else: cur=[f,f,g,x["phase"]]; runs.append(cur)
  print(S,"planted floats >2 cm lasting 3+ frames:",[(a,b,"%.1f"%(100*g),"ph"+p) for a,b,g,p in runs if b-a>=2])
sp=sorted(((abs(F(b,"hips_y")-F(a,"hips_y"))/F(b,"dt"),b["frame"]) for a,b in zip(R,R[1:]) if b["section"]=="stairs"),reverse=True)
print("fastest hips:",[("%.2f"%v,f) for v,f in sp[:3]])

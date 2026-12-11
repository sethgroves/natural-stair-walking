import csv,sys,re,math
fn=sys.argv[1]; r=list(csv.DictReader(open(fn))); F=lambda x,k: float(x[k])
fl=[(m[0],float(m[1]),float(m[2])) for m in re.findall(r"flight (\S+): steps from z (\S+) to (\S+),",open(fn[:-4]+".txt").read())]
def stats(seg,name):
  if len(seg)<20: return
  hip=[F(x,"hips_y")-max(F(x,"L_ground") if x["L_planted"]=="1" else -9,F(x,"R_ground") if x["R_planted"]=="1" else -9) for x in seg]
  hip=[h for h in hip if h<5]
  lean=[F(x,"lean") for x in seg]
  dist=sum(math.hypot(F(seg[i],"root_x")-F(seg[i-1],"root_x"),F(seg[i],"root_z")-F(seg[i-1],"root_z")) for i in range(1,len(seg)))
  t=sum(F(x,"dt") for x in seg[1:])
  lands=sum(1 for i in range(1,len(seg)) for S in "LR" if seg[i][S+"_planted"]=="1" and seg[i-1][S+"_planted"]=="0")
  up=sum(1 for l in lean if l>0.5)/len(lean)
  print(f"  {name:12} speed {dist/t:.2f} m/s, step {dist/max(lands,1):.2f} m | hips above support {sum(hip)/len(hip)*100:.1f} cm | lean mean {sum(lean)/len(lean):.1f} max {max(lean):.1f} deg, leaning {up*100:.0f}% of the time")
stats([x for x in r if x["phase"]=="0" and F(x,"root_z")<-1.5],"flat")
for ph in "01":
  for n,a,b in fl: stats([x for x in r if x["phase"]==ph and a+0.3<=F(x,"root_z")<=b-0.3], f"{n} {'up' if ph=='0' else 'down'}")

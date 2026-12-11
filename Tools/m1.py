import csv,sys,re
# per run: rule checks, slide on stairs, snaps/whips (rest/drill), clips, and the planner's rule line
for b in sys.argv[1:]:
  b=b.replace(".csv","")
  t=open(b+".txt",encoding="utf-8").read()
  r=list(csv.DictReader(open(b+".csv"))); ph={int(x["frame"]):x["phase"] for x in r}
  c={}
  for l in t.splitlines():
    m=re.match(r"\s+(snap|leg whip): \D*(\d+) .*frames (\d+)-",l)
    if m: k=(m.group(1),"drill" if ph.get(int(m.group(3)))=="3" else "rest"); c[k]=c.get(k,0)+1
  slide=[l for l in t.splitlines() if l.startswith(("stairs:","flat:"))]
  rule=[l for l in t.splitlines() if l.startswith("step planner rules")]
  clips=re.search(r"^clips .*: (\d+)",t,re.M).group(1)
  print("==",b.split("measurements")[-1].strip("\\/"))
  print("  snaps rest/drill %d/%d | whips rest/drill %d/%d | clips %s"%(c.get(("snap","rest"),0),c.get(("snap","drill"),0),c.get(("leg whip","rest"),0),c.get(("leg whip","drill"),0),clips))
  for l in slide: print("  "+l[:150])
  for l in rule: print("  "+l)

using System.Reflection; using System.Runtime.InteropServices; using System.Runtime.CompilerServices;
unsafe static class X{
 [DllImport("kernel32",CharSet=CharSet.Unicode)] static extern nint LoadLibraryExW(string p,nint f,uint fl);
 [DllImport("kernel32")] static extern nint GetProcAddress(nint m,[MarshalAs(UnmanagedType.LPStr)]string n);
 static bool _bad; public static void Say(bool ok,string what){ Console.WriteLine((ok?"ok   ":"FAIL ")+what); Console.Out.Flush(); _bad|=!ok; }
 static List<nint> T=new(); static List<(nint Target,nint Detour)> Made=new();
 [UnmanagedCallersOnly] static int Create(nint t,nint d,nint* o){*o=t;T.Add(t);Made.Add((t,d));return 0;} [UnmanagedCallersOnly] static int Ok(nint t)=>0;
 public static readonly List<nint> Removed=new(); [UnmanagedCallersOnly] static int Remove(nint t){Removed.Add(t);return 0;}
 // Parts that the mod can do without (src/qcmp/Groups.cs): it starts without them.
 static readonly string[] MayBeOff=["Sync.InitBoss","Sync.InitElevators","Sync.InitPropellers","Sync.InitBeacons","Sync.InitTally","Sync.InitShots","Sync.InitDroneView","Sync.InitRestore","Sync.InitThrows","Intro.Init","OwnBody.Init","MapMarks.Init","Pings.Init","ToolEffects.Init"];
 static void Main(string[] a){ var g=a[0]; var M=LoadLibraryExW(g+"\\GameAssembly.dll",0,8); nint U(string s)=>Marshal.StringToCoTaskMemUTF8(s);
  ((delegate* unmanaged<nint,void>)GetProcAddress(M,"il2cpp_set_data_dir"))(U(g+"\\Quadrillion_Carrots_Data\\il2cpp_data")); ((delegate* unmanaged<nint,int>)GetProcAddress(M,"il2cpp_init"))(U("x"));
  var A=Assembly.LoadFrom(a[1]); var BF=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic; Type Q(string n)=>A.GetType("Qcmp."+n)!;
  var apiT=Q("HostApi"); object api=Activator.CreateInstance(apiT)!; var h=GCHandle.Alloc(new byte[64],GCHandleType.Pinned);
  nint* raw=(nint*)h.AddrOfPinnedObject(); raw[0]=1; raw[1]=(nint)(delegate* unmanaged<nint,nint,nint*,int>)&Create; for(int i=2;i<4;i++) raw[i]=(nint)(delegate* unmanaged<nint,int>)&Ok; raw[4]=(nint)(delegate* unmanaged<nint,int>)&Remove;
  Q("Hooks").GetField("Api",BF)!.SetValue(null,Marshal.PtrToStructure((nint)raw,apiT)); Q("Hooks").GetMethod("Collect",BF)!.Invoke(null,[]);
  bool Run(Type t,MethodInfo m,object?[] p){ int k=T.Count; try{ m.Invoke(null,p); Say(true,$"{t.Name}.{m.Name} hooks+{T.Count-k}"); return true; }catch(Exception e){ var x=e.InnerException??e; if(MayBeOff.Contains($"{t.Name}.{m.Name}")) Console.WriteLine($"off  {t.Name}.{m.Name}: {x.Message}"); else Say(false,$"{t.Name}.{m.Name}: {x.GetType().Name} {x.Message}"); return false; } }
  foreach(var n in new[]{"TryBind"}){var m=Q("Il2Cpp").GetMethod(n,BF); if(m!=null) Run(Q("Il2Cpp"),m,m.GetParameters().Length==0?[]:[M]);}
  Run(Q("Il2Cpp"),Q("Il2Cpp").GetMethod("CheckLayout",BF)!,[]);
  Run(Q("Il2Cpp"),Q("Il2Cpp").GetMethod("LoadImages",BF)!,[]); Run(Q("Names"),Q("Names").GetMethod("Load",BF)!,[]); Run(Q("Unity"),Q("Unity").GetMethod("Init",BF)!,[]);
  foreach(var tn in new[]{"Sync","Menu","Unity","Chat","ChatUi","Avatar","RemoteAvatar","Probe","AvatarModel","Content","Controller","Intro","ModSounds","OwnBody","MapMarks","Pad","Pings","ToolEffects"}){ var t=Q(tn); if(t==null) continue; foreach(var m in t.GetMethods(BF).Where(m=>m.Name.StartsWith("Init")&&m.GetParameters().Length==0).OrderBy(m=>m.Name=="Init"?0:1)) if(!Run(t,m,[])&&m.Name=="Init") break; } // the others build on that one
  Kinds.Check(A,M,Made);
  if(_bad) Environment.Exit(1); // the rest would only fail for the same reasons, or crash
  Objectives(Q);
  Lists.Check(A);
  string Name(long t)=>Kinds.Methods.TryGetValue((nint)t,out var ms)?Kinds.Name(ms[^1]):"?";
  int pe=*(int*)(M+60); int ns=*(short*)(M+pe+6),os=*(short*)(M+pe+20); byte* s0=(byte*)(M+pe+24+os); var set=new Dictionary<long,int>(); foreach(var t in T) set[t]=0;
  for(int i=0;i<ns;i++){ var s=s0+40*i; if((*(uint*)(s+36)&0x20000000)==0) continue; byte* b=(byte*)M+*(uint*)(s+12); uint n=*(uint*)(s+8); for(uint q=0;q+5<n;q++) if(b[q]==0xE8||b[q]==0xE9){ long to=(long)(b+q+5)+*(int*)(b+q+1); if(set.TryGetValue(to,out var c)) set[to]=c+1; } }
  // Options the game's current code refuses, and why.
  { var o=(Array)Q("Option").GetField("All",BF)!.GetValue(null)!; var pr=(string[])Q("Tweaks").GetField("Problem",BF)!.GetValue(null)!; var by=(List<string>[])Q("Tweaks").GetField("Bypass",BF)!.GetValue(null)!;
    for(int i=0;i<pr.Length;i++) if(pr[i]!=""||by[i].Count>0) Console.WriteLine($"option {o.GetValue(i)!.GetType().GetProperty("Key")!.GetValue(o.GetValue(i))}: {pr[i]} bypass: {string.Join(", ",by[i])}"); }
  Missing.Check(A);
  if(a.Length>2) foreach(var spec in a[2].Split(',')){ var d=spec.LastIndexOf('.'); var k=(nint)Q("Il2Cpp").GetMethod("Class",BF)!.Invoke(null,["Assembly-CSharp",spec[..d],spec[(d+1)..]])!; Console.WriteLine("class "+spec); nint it=0,mm;
    while((mm=((delegate* unmanaged<nint,nint*,nint>)GetProcAddress(M,"il2cpp_class_get_methods"))(k,&it))!=0) Console.WriteLine("  "+Q("Sync").GetMethod("MethodName",BF)!.Invoke(null,[mm])+" "+Q("Sync").GetMethod("Signature",BF)!.Invoke(null,[mm])); }
  Console.WriteLine("callers:"); foreach(var(t,c) in set) Console.WriteLine($"{Name(t)} {c}"); Console.Out.Flush(); Environment.Exit(_bad?1:0);
 }
 // The game's own TutorialRun counts what a player does; what the others are told must leave them just as far, in any order.
 static void Objectives(Func<string,Type> Q){ var BF=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic; var S=Q("Sync"); var I=Q("Il2Cpp");
  object? Call(Type t,string n,params object[] p)=>t.GetMethod(n,BF,p.Select(x=>x.GetType()).ToArray())!.Invoke(null,p); int Off(string f)=>(int)S.GetField(f,BF)!.GetValue(null)!; nint P(string f)=>(nint)S.GetField(f,BF)!.GetValue(null)!;
  void Make(nint k,nint o){ nint wrong=0; ((delegate* unmanaged<nint,nint,nint,nint*,nint>)(nint)Call(I,"Proc","il2cpp_runtime_invoke")!)((nint)Call(I,"Method",k,".ctor",0)!,o,0,&wrong); if(wrong!=0) Say(false,"a constructor threw"); }
  nint C(string n)=>(nint)Call(I,"Class","Assembly-CSharp","QuadrillionCarrots",n)!; nint New(string n,bool ctor=false){ var k=C(n); var o=(nint)Call(I,"New",k)!; Call(I,"Pin",o); if(ctor) Make(k,o); return o; }
  nint Text(string s){ var o=(nint)Call(I,"NewString",s)!; Call(I,"Pin",o); return o; }
  var newArray=(delegate* unmanaged<nint,nuint,nint>)(nint)Call(I,"Proc","il2cpp_array_new")!;
  *(int*)((nint)Call(I,"Class","UnityEngine.CoreModule","UnityEngine","Object")!+0xdc)=1; // its static constructor asks the engine, which isn't here: as if it had run
  // carrots (3), a key, a gate, a key in the barn, another gate that needs both
  (string Id,int What,int Target,string? Place,int[] Needs)[] steps=[("carrots",0,3,null,[]),("key",4,1,null,[]),("gate",7,1,null,[]),("barn-key",6,1,"barn",[]),("gate2",7,1,null,[2,3])];
  var made=steps.Select(x=>{ var o=New("TutorialStepConfig"); *(nint*)(o+0x10)=1 /* not destroyed, for Unity */; *(nint*)(o+Off("_stepIdOff"))=Text(x.Id); *(int*)(o+Off("_stepConditionOff"))=x.What; *(int*)(o+Off("_stepTargetOff"))=x.Target; if(x.Place!=null) *(nint*)(o+0x48)=Text(x.Place); return o; }).ToArray();
  nint Array(int[] which){ var a=newArray(C("TutorialStepConfig"),(nuint)which.Length); Call(I,"Pin",a); for(int i=0;i<which.Length;i++) ((nint*)(a+0x20))[i]=made[which[i]]; return a; }
  for(int i=0;i<made.Length;i++) *(nint*)(made[i]+0x50)=Array(steps[i].Needs);
  var config=New("TutorialConfig"); *(nint*)(config+0x10)=1; *(nint*)(config+Off("_configStepsOff"))=Array([0,1,2,3,4]);
  // Its constructor needs Unity: the lists it makes are made here.
  void Fill(nint o,string owner,string field){ var f=(nint)Call(I,"Field",C(owner),field)!; var k=((delegate* unmanaged<nint,nint>)(nint)Call(I,"Proc","il2cpp_class_from_type")!)(((delegate* unmanaged<nint,nint>)(nint)Call(I,"Proc","il2cpp_field_get_type")!)(f)); var made=(nint)Call(I,"New",k)!; Call(I,"Pin",made); Make(k,made); *(nint*)(o+(int)Call(I,"FieldOffset",C(owner),field)!)=made; }
  nint Run(){ var progress=New("TutorialProgress",true); var run=New("TutorialRun"); Fill(progress,"TutorialProgress","Counts"); Fill(progress,"TutorialProgress","UnlockedGateIds"); Fill(run,"TutorialRun","_eligible");
   *(nint*)(run+Off("_runConfigOff"))=config; *(nint*)(run+Off("_runProgressOff"))=progress; return run; }
  int Count(nint run,string id){ var d=*(nint*)(*(nint*)(run+Off("_runProgressOff"))+Off("_countsOff")); var e=*(nint*)(d+0x18); for(int i=0;e!=0&&i<*(int*)(d+0x20);i++) if((string?)Call(I,"ReadString",*(nint*)(e+0x20+i*24+8))==id) return *(int*)(e+0x20+i*24+16); return 0; }
  var add=S.GetMethod("AddToSteps",BF)!; var report=(delegate* unmanaged<nint,int,int,nint,nint,nint,void>)(*(nint*)P("_report"));
  List<(string Id,int Add)> Do(nint run,int what,int amount,string? place,string? gate){ var b=steps.Select(x=>Count(run,x.Id)).ToArray(); report(run,what,amount,place==null?0:Text(place),gate==null?0:Text(gate),P("_report")); return [..steps.Select((x,i)=>(x.Id,Count(run,x.Id)-b[i])).Where(x=>x.Item2>0)]; }
  nint one=Run(),two=Run(); var fromOne=new List<(List<(string,int)>,string)>(); var fromTwo=new List<(List<(string,int)>,string)>();
  fromOne.Add((Do(one,0,1,null,null),"")); fromTwo.Add((Do(two,0,1,null,null),"")); fromTwo.Add((Do(two,4,1,null,null),"")); fromOne.Add((Do(one,7,1,null,"g1"),"g1")); fromTwo.Add((Do(two,6,1,"barn",null),""));
  foreach(var (a,g) in fromOne) add.Invoke(null,[two,a,g]); foreach(var (a,g) in fromTwo) add.Invoke(null,[one,a,g]);
  var again=Do(two,7,1,null,"g1"); var second=Do(two,7,1,null,"g2"); add.Invoke(null,[one,second,"g2"]);
  add.Invoke(null,[one,new List<(string,int)>{("carrots",int.MaxValue),("unknown",1)},""]); add.Invoke(null,[two,new List<(string,int)>{("carrots",1)},""]);
  string Show(nint run)=>string.Join(" ",steps.Select(x=>x.Id+"="+Count(run,x.Id)));
  bool ok=again.Count==0&&second.Count==1&&Show(one)==Show(two)&&steps.All(x=>Count(one,x.Id)==x.Target);
  Say(ok,$"objectives of two players: {Show(one)} | {Show(two)}");
 }}

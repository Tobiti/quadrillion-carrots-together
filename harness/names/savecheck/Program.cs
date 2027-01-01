// Proves the save redirect and the write guard with the game's own storage code and the real hooks, in a scratch folder,
// without starting the game. Usage: savecheck <game dir> <qcmp.dll (managed)> <build\version.dll> <empty scratch dir>
using System.Reflection; using System.Runtime.InteropServices;
unsafe static class X{
 [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)] static extern nint LoadLibraryExW(string p,nint f,uint fl);
 [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)] static extern nint CreateFileW(string p,uint a,uint s,nint x,uint d,uint f,nint t);
 [DllImport("kernel32",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool ReplaceFileW(string a,string b,string? c,uint f,nint x,nint y);
 static nint M,V; static int bad; static nint U(string s)=>Marshal.StringToCoTaskMemUTF8(s);
 static nint P(string n)=>NativeLibrary.GetExport(M,n);
 static void Check(bool ok,string what){ Console.WriteLine((ok?"ok   ":"FAIL ")+what); if(!ok) bad++; Console.Out.Flush(); }
 static bool Throws(Action a){ try{a(); return false;}catch(Exception e) when(e is IOException or UnauthorizedAccessException){return true;} }
 [UnmanagedCallersOnly] static int Create(nint t,nint d,nint* o)=>0; [UnmanagedCallersOnly] static int Ok(nint t)=>0;
 static void Main(string[] a){
  string g=a[0], root=Path.GetFullPath(a[3]), fake=root+@"\Real Game", redir=root+@"\test-saves"; Directory.CreateDirectory(fake+@"\Game"); Directory.CreateDirectory(redir);
  V=LoadLibraryExW(Path.GetFullPath(a[2]),0,8); M=LoadLibraryExW(g+"\\GameAssembly.dll",0,8);
  ((delegate* unmanaged<nint,void>)P("il2cpp_set_data_dir"))(U(g+"\\Quadrillion_Carrots_Data\\il2cpp_data")); ((delegate* unmanaged<nint,int>)P("il2cpp_init"))(U("x"));
  var A=Assembly.LoadFrom(a[1]); var BF=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic; Type Q(string n)=>A.GetType("Qcmp."+n)!;
  object? R(string t,string m,params object?[] p){ var c=Q(t).GetMethods(BF).First(x=>x.Name==m&&x.GetParameters().Length==p.Length&&x.GetParameters().Zip(p).All(z=>z.Second==null||z.First.ParameterType.IsInstanceOfType(z.Second))); try{return c.Invoke(null,p);}catch(TargetInvocationException e){throw e.InnerException!;} }
  // the loader's real version-2 API
  var raw=(nint*)NativeMemory.AllocZeroed(64); ((delegate* unmanaged<nint*,void>)NativeLibrary.GetExport(V,"qc_api_test"))(raw);
  Q("Hooks").GetField("Api",BF)!.SetValue(null,Marshal.PtrToStructure((nint)raw,Q("HostApi")));
  R("Il2Cpp","TryBind"); R("Il2Cpp","LoadImages"); R("Names","Load");
  Q("Saves").GetField("_persistent",BF)!.SetValue(null,fake);
  var cfg=Activator.CreateInstance(Q("Config"))!; void Cfg(string n,object v)=>Q("Config").GetField(n)!.SetValue(cfg,v);
  nint Cls(string n)=>(nint)R("Il2Cpp","Class","TryMyGames.Platform","TryMyGames.Platform",n)!; nint Str(string s)=>(nint)R("Il2Cpp","NewString",s)!;
  var fr=Cls("FileRecovery");
  nint Mth(nint k,string n,int c)=>(nint)R("Il2Cpp","Method",k,n,c)!;
  var inv=(delegate* unmanaged<nint,nint,nint*,nint*,nint>)P("il2cpp_runtime_invoke");
  (nint r,string? ex) Inv(nint m,nint o,params nint[] ps){ nint e=0; nint r; fixed(nint* pp=ps) r=inv(m,o,pp,&e); string? x=null; if(e!=0){ var k=((delegate* unmanaged<nint,nint>)P("il2cpp_object_get_class"))(e); x=Marshal.PtrToStringUTF8(((delegate* unmanaged<nint,nint>)P("il2cpp_class_get_name"))(k)); } return (r,x); }
  // Like CreateRecovery: the two paths in their fields (StoragePath itself needs a running Unity).
  int Off(string f)=>(int)R("Il2Cpp","FieldOffset",fr,f)!;
  nint Rec(string file){ var o=((delegate* unmanaged<nint,nint>)P("il2cpp_object_new"))(fr); ((delegate* unmanaged<nint,byte,nint>)P("il2cpp_gchandle_new"))(o,1);
   R("Il2Cpp","SetRef",o,Off("_primary"),Str(fake+"\\"+file)); R("Il2Cpp","SetRef",o,Off("_history"),Str(fake+".recovery\\"+file)); return o; }
  string? Write(nint o,string t){ var d=System.Text.Encoding.UTF8.GetBytes(t); var bc=((delegate* unmanaged<nint,nint,nint,nint>)P("il2cpp_class_from_name"))(((delegate* unmanaged<nint>)P("il2cpp_get_corlib"))(),U("System"),U("Byte"));
   var arr=((delegate* unmanaged<nint,nuint,nint>)P("il2cpp_array_new"))(bc,(nuint)d.Length); Marshal.Copy(d,0,arr+32,d.Length); return Inv(Mth(fr,"Write",1),o,arr).ex; }
  string[] Snap()=>Directory.GetFiles(root,"*",SearchOption.AllDirectories).Where(f=>f.StartsWith(fake)).OrderBy(f=>f).Select(f=>f+Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))).ToArray();

  // 1. As the game is without the mod: writes land in the "real" folder (so the test really exercises that path).
  Cfg("SaveDir",""); Cfg("SaveAll",false); R("Session","SetSavesFrom",cfg);
  var world=Rec("Game/World.bin"); var glob=Rec("Game/Global.ns.json");
  var ex=Write(world,"MY REAL SAVE"); Check(ex==null&&File.ReadAllText(fake+@"\Game\World.bin")=="MY REAL SAVE","the game's code writes to the normal folder "+ex);
  ex=Write(glob,"MY SETTINGS"); Check(ex==null&&File.Exists(fake+@"\Game\Global.ns.json"),"and other files "+ex);
  var before=Snap(); Console.WriteLine("     "+string.Join("\n     ",Directory.GetFiles(root,"*",SearchOption.AllDirectories)));

  // 2. Guard alone, with no redirect: the game's own code must fail, not write.
  Cfg("SaveDir",redir); Cfg("SaveAll",true); R("Saves","Guard",redir,true);
  ex=Write(world,"TEST WORLD"); Check(ex!=null&&Snap().SequenceEqual(before),"guard alone: the game's write fails ("+ex+"), nothing changed");
  string w=fake+@"\Game\World.bin", o2=root+@"\other.bin"; File.WriteAllText(o2,"x");
  Check(Throws(()=>File.WriteAllText(w,"x")),"guard: write"); Check(Throws(()=>File.Delete(w)),"guard: delete"); Check(Throws(()=>File.Move(o2,w,true)),"guard: move over"); Check(Throws(()=>File.Move(w,o2+"2")),"guard: move away");
  Check(Throws(()=>File.Copy(o2,w,true)),"guard: copy over"); Check(!ReplaceFileW(w,o2,null,0,0,0),"guard: replace"); Check(Throws(()=>File.WriteAllText(w.Replace('\\','/').ToUpperInvariant(),"x")),"guard: / and capitals");
  Check(Throws(()=>File.WriteAllText(@"\\?\"+w,"x")),@"guard: \\?\ path"); Check(Throws(()=>File.WriteAllText(fake+@"\Game\..\Game\new.bin","x")),"guard: .. and a new file"); Check(File.ReadAllText(w)=="MY REAL SAVE","guard: reading still works"); Check(Snap().SequenceEqual(before),"guard: nothing changed");

  // 3. Redirect + guard, as a test copy.
  R("Session","SetSavesFrom",cfg); R("Saves","InitHooks",fake);
  ex=Write(world,"TEST WORLD"); Check(ex==null&&File.ReadAllText(redir+@"\Game\World.bin")=="TEST WORLD","test copy: the game's write goes to save_dir "+ex);
  ex=Write(world,"TEST WORLD 2"); Check(ex==null&&File.ReadAllText(redir+@"\Game\World.bin")=="TEST WORLD 2","test copy: a second write too "+ex);
  ex=Write(glob,"TEST SETTINGS"); Check(ex==null&&File.ReadAllText(redir+@"\Game\Global.ns.json")=="TEST SETTINGS","test copy: other files too "+ex);
  var later=Rec("Game/World.bin"); // made after the redirect, like a fresh boot
  File.WriteAllText(redir+@"\Game\World.bin","CHANGED OUTSIDE"); ex=Write(world,"x"); Check(ex!=null,"an exception of the game passes through the hook ("+ex+")");
  Check(Directory.Exists(redir+@"\recovery\Game"),"test copy: history in save_dir"); Check(Snap().SequenceEqual(before),"test copy: the real folder is untouched");

  // 4. Home again: the player's own save can be written, from the state it was left in.
  Cfg("SaveDir",""); Cfg("SaveAll",false); R("Session","SetSavesFrom",cfg);
  ex=Write(world,"MY REAL SAVE 2"); Check(ex==null&&File.ReadAllText(w)=="MY REAL SAVE 2","home again: own save written "+ex); before=Snap();

  // 5. A player in a friend's world: the world goes elsewhere, their own settings stay theirs. First the guard alone, as if the redirect didn't work.
  redir=root+@"\client-save"; R("Saves","Guard",redir,false); ex=Write(world,"FRIEND WORLD"); Check(ex!=null&&Snap().SequenceEqual(before),"client, guard alone: the game's write fails ("+ex+"), own save untouched");
  Q("Session").GetProperty("SaveRedirect",BF)!.SetValue(null,redir);
  var fresh=Rec("Game/World.bin"); ex=Write(fresh,"FRIEND WORLD"); Check(ex==null&&File.ReadAllText(redir+@"\Game\World.bin")=="FRIEND WORLD","client: the world goes to client-save "+ex); Check(Snap().SequenceEqual(before),"client: own save untouched");
  ex=Write(glob,"MY SETTINGS 2"); Check(ex==null&&File.ReadAllText(fake+@"\Game\Global.ns.json")=="MY SETTINGS 2","client: own settings still saved "+ex);

  // The mod's start failed after all that: its hooks are off, and the game writes where it always does.
  R("Hooks","AllOff"); R("Saves","Guard","",false); ex=Write(world,"MY REAL SAVE 3"); Check(ex==null&&File.ReadAllText(w)=="MY REAL SAVE 3","the mod stands aside: own save written "+ex);

  // 6. A copy of the world put back as README.md says ("Copies of your world"): the game takes it, although it has newer states
  // in its history, and goes on saving. Only without World.bin it takes the newest of those.
  // The game reads its save with a function that makes a world of the bytes; here it is Convert.ToBase64String.
  nint Get(string f,params nint[] p)=>p.Length==1?((delegate* unmanaged<nint,nint>)P(f))(p[0]):((delegate* unmanaged<nint,uint,nint>)P(f))(p[0],(uint)p[1]);
  var corlib=((delegate* unmanaged<nint>)P("il2cpp_get_corlib"))(); var conv=((delegate* unmanaged<nint,nint,nint,nint>)P("il2cpp_class_from_name"))(corlib,U("System"),U("Convert"));
  nint toText=0,it=0; for(nint m;(m=((delegate* unmanaged<nint,nint*,nint>)P("il2cpp_class_get_methods"))(conv,&it))!=0;) if(Marshal.PtrToStringUTF8(Get("il2cpp_method_get_name",m))=="ToBase64String"&&Get("il2cpp_method_get_param_count",m)==1) toText=m;
  var func=Get("il2cpp_class_from_type",Get("il2cpp_method_get_param",Mth(fr,"Read",1),0)); var decode=((delegate* unmanaged<nint,nint>)P("il2cpp_object_new"))(func);
  ((delegate* unmanaged<nint,byte,nint>)P("il2cpp_gchandle_new"))(decode,1); Check(toText!=0&&Inv(Mth(func,".ctor",2),decode,0,(nint)(&toText)).ex==null,"the reading function is there");
  string Loads(nint o){ var (r,x)=Inv(Mth(fr,"Read",1),o,decode); var t=r==0?0:*(nint*)(r+16); return x??(t==0?"nothing":System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(new string((char*)(t+20),0,*(int*)(t+16))))); }
  string one=root+@"\copy.bin"; var now=Rec("Game/World.bin"); string got=Loads(now); Check(got=="MY REAL SAVE 3","the game loads its save: "+got);
  ex=Write(now,"BEFORE FRIENDS"); File.Copy(w,one); foreach(var t in new[]{"WITH FRIENDS 1","WITH FRIENDS 2","WITH FRIENDS 3","WITH FRIENDS 4","WITH FRIENDS 5"}) ex+=Write(now,t);
  Check(ex==""&&File.ReadAllText(w)=="WITH FRIENDS 5"&&Directory.GetFiles(fake+@".recovery\Game\World.bin","*.bak").Length==3,"six saves later, three older ones in its history "+ex);
  File.Copy(one,w,true); now=Rec("Game/World.bin"); got=Loads(now); Check(got=="BEFORE FRIENDS"&&File.ReadAllText(w)=="BEFORE FRIENDS","a copy put back is what it loads: "+got);
  ex=Write(now,"GOING ON FROM THE COPY"); Check(ex==null&&File.ReadAllText(w)=="GOING ON FROM THE COPY","and it saves from there "+ex);
  File.Copy(one,w,true); ex=Write(now,"x"); Check(ex!=null&&File.ReadAllText(w)=="BEFORE FRIENDS","put back while the game runs: it refuses to save ("+ex+"), so close it first");
  File.Delete(w); got=Loads(Rec("Game/World.bin")); Check(got=="BEFORE FRIENDS"||got.StartsWith("WITH FRIENDS"),"World.bin deleted: it takes one of its history: "+got);

  // 7. Is every use of the hooked functions a real call (not a copy inlined somewhere)?
  int pe=*(int*)(M+60),ns=*(short*)(M+pe+6),os=*(short*)(M+pe+20); byte* s0=(byte*)(M+pe+24+os);
  foreach(var(n,c) in new[]{("Read",1),("Write",1),("ArchiveAndReset",0),("EnsureUnchanged",0),("Commit",1),("LockHistory",0),("WriteVerified",2)}){ long t=*(nint*)Mth(fr,n,c); int k=0; for(int i=0;i<ns;i++){var s=s0+40*i; if((*(uint*)(s+36)&0x20000000)==0) continue; byte* b=(byte*)M+*(uint*)(s+12); uint z=*(uint*)(s+8); for(uint q=0;q+5<z;q++) if((b[q]==0xE8||b[q]==0xE9)&&(long)(b+q+5)+*(int*)(b+q+1)==t) k++;} Console.WriteLine($"     callers of {n}: {k}"); }
  Console.WriteLine(bad==0?"RESULT: PASS":$"RESULT: {bad} FAILED"); Console.Out.Flush(); Environment.Exit(bad==0?0:1);
 }}

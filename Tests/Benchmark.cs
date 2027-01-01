using System.Diagnostics;

// Opt-in synthetic comparison. Each library lives in a temporary directory.
internal static class Benchmark
{
    internal static void Run()
    {
        var temp=Directory.CreateTempSubdirectory("ct-benchmark-");
        try {
            foreach(int size in new[]{100,1000,5000,10000})
            {
                var random=new Random(42);
                var lib=new Library();
                for(int i=0;i<Math.Max(5,size/100);i++)
                    lib.Items.Add(new Entry{ Folder=true, Name="Раздел "+i, Keys=["группа"+i] });
                int folders=lib.Items.Count;
                for(int i=0;i<size;i++){
                    var f=new FieldSpec{Name="Имя"};
                    lib.Items.Add(new Entry{Parent=lib.Items[i%folders].Id,Order=i,Keys=[$"тест{i:D5}"],
                        Fields=i%5==1?[f]:[], Text="Ваш заказ "+i+" готов."+(i%5==1?" "+f.Token:"")+" Спасибо за обращение 🙌"});
                }
                var cat=new Catalog(lib); var matcher=new Matcher(cat);
                int sink=0;
                void Bench(string title,int repeats,Action action) {
                    for(int i=0;i<Math.Min(15,repeats);i++) action();
                    GC.Collect(); GC.WaitForPendingFinalizers();
                    var times=new double[repeats]; long alloc=GC.GetAllocatedBytesForCurrentThread();
                    for(int i=0;i<repeats;i++){
                        long start=Stopwatch.GetTimestamp();action();
                        times[i]=Stopwatch.GetElapsedTime(start).TotalMicroseconds;
                    }
                    alloc-=GC.GetAllocatedBytesForCurrentThread();
                    Array.Sort(times);
                    double At(double p)=>times[(int)Math.Ceiling(p*repeats)-1];
                    Console.WriteLine(FormattableString.Invariant($"{size},{title},{repeats},{At(.50):F3},{At(.95):F3},{At(.99):F3},{-alloc/repeats}"));
                }
                var first=lib.Items[folders]; var item=lib.Items[folders+1];
                Bench("key",10000,()=>{var e=lib.Items[folders+random.Next(size)]; Hit? h=null;foreach(var c in e.Keys[0])h=matcher.Feed(c);if(h?.Item.Id!=e.Id)throw new Exception();});
                Bench("tree",250,()=>sink+=cat.Outline(new HashSet<Guid>()).Count());
                Bench("navigate1000",1000,()=>{for(int j=0;j<1000;j++)sink+=cat.Menu(first.Parent!.Value).Length;});
                Bench("search",300,()=>sink+=cat.Search("заказ 9857").Count());
                Bench("dynamic",2000,()=>sink+=new FieldSession(cat,item,()=>throw new Exception()).Complete(new Dictionary<Guid,string>()).Text.Length);
                using var store=new Store(Path.Combine(temp.FullName,$"{size}.db"),temp.FullName); store.Save(lib);
                var persist=typeof(Store).GetMethod("SaveChanges")?.CreateDelegate<Action<Catalog,Catalog>>(store);
                Bench("save",40,()=>{
                    var updated=lib.Put(item with { Name="Обращение "+sink++ });
                    var index=new Catalog(updated);
                    if(persist==null)store.Save(updated,lib);else persist(index,cat);
                });
                Bench("load",5,()=>sink+=store.Load().Items.Count);
                Bench("index",6,()=>sink+=new Catalog(lib).FolderCount+new Matcher(cat).GetHashCode());
                var path=Path.Combine(temp.FullName,"library.context");
                Bench("export",4,()=>Exchange.Write(path,lib));
                Bench("import",4,()=>sink+=Exchange.Read(path).Items.Count);
                GC.KeepAlive(sink);
            }
        } finally {temp.Delete(true);}
    }
}

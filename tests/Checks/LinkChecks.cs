using RelayDeck;

internal static class LinkChecks
{
    public static int Audit(IReadOnlyList<Profile> profiles)
    {
        var files=new Dictionary<string,List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach(var profile in profiles)
        {
            string projects=Path.Combine(profile.Directory,"projects");
            int count=0;
            if(Directory.Exists(projects))
            foreach(var dir in Directory.EnumerateDirectories(projects))
            foreach(var file in Directory.EnumerateFiles(dir,"*.jsonl"))
            {
                if(!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file),"D",out _))continue;
                var key=Path.GetRelativePath(projects,file);
                if(!files.TryGetValue(key,out var ids))files[key]=ids=[];
                ids.Add(TranscriptLinks.Identity(file));
                count++;
            }
            Console.WriteLine("Profile session paths: "+count);
        }
        int matching=files.Values.Count(ids=>ids.Count==profiles.Count && ids.Distinct().Count()==1);
        Console.WriteLine($"Same file in every profile: {matching}/{files.Count}");
        return matching==files.Count && matching>0 ? 0 : 1;
    }

    public static void Run(Action<bool,string> check)
    {
        var root=Path.GetFullPath("artifacts/Checks/links-"+Guid.NewGuid().ToString("N")[..8]);
        Profile Make(string name)=>new(name,Directory.CreateDirectory(Path.Combine(root,name)).FullName);
        var a=Make("A");
        var b=Make("계정 B");
        var c=Make("C");
        Profile[] all=[a,b,c];
        var links=new TranscriptLinks(root);
        string FileFor(Profile p,string project,Guid id)=>Path.Combine(p.Directory,"projects",project,id+".jsonl");
        string Write(Profile p,string project,Guid id,string body)
        {
            string path=FileFor(p,project,id);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path,body);
            return path;
        }
        var id=Guid.NewGuid();
        var original=Write(a,"project",id,"{\"type\":\"user\"}\n");
        var second=Write(b,"second",id,"other project");
        var otherId=Guid.NewGuid();
        var other=Write(b,"project",otherId,"another session");
        var longProject=new string('x',180);
        Write(a,longProject,Guid.NewGuid(),"long");
        Write(a,Path.Combine("project","subagents"),Guid.NewGuid(),"internal");
        File.WriteAllText(Path.Combine(a.Directory,"projects","project","not-a-session.jsonl"),"ignored");
        Directory.CreateDirectory(Path.Combine(a.Directory,"projects","project","memory"));
        File.WriteAllText(Path.Combine(a.Directory,"projects","project","memory","MEMORY.md"),"private");
        File.WriteAllText(Path.Combine(a.Directory,"settings.json"),"account A");
        File.WriteAllText(Path.Combine(b.Directory,"settings.json"),"account B");
        var result=links.Sync(all,true);
        check(result==new TranscriptLinks.Result(4,8,0),"all projects shared, including same ID across two projects and long paths");
        check(Audit(all)==0,"all three accounts have identical NTFS file identities");
        var alias=FileFor(b,"project",id);
        var third=FileFor(c,"project",id);
        check(TranscriptLinks.SameFile(original,alias) && !TranscriptLinks.SameFile(original,second) &&
            TranscriptLinks.SameFile(other,FileFor(a,"project",otherId)),"bidirectional native session discovery");
        File.AppendAllText(alias,"{\"type\":\"assistant\"}\n");
        check(File.ReadAllText(original)==File.ReadAllText(third) && File.ReadAllText(original).Contains("assistant"),
            "writing under B immediately updates A and C");
        check(!Directory.Exists(Path.Combine(c.Directory,"projects","project","memory")) &&
            !Directory.Exists(Path.Combine(c.Directory,"projects","project","subagents")) &&
            !File.Exists(Path.Combine(c.Directory,"projects","project","not-a-session.jsonl")) &&
            File.ReadAllText(Path.Combine(b.Directory,"settings.json"))=="account B","no memory, subagents or account settings linked");
        check(new TranscriptLinks(root).Sync(all,true)==result,"idempotent after restart");
        var added=Guid.NewGuid();
        Write(c,"new-project",added,"from C");
        check(links.Sync(all,true,false).Sessions==5 && File.ReadAllText(FileFor(b,"new-project",added))=="from C",
            "new sessions propagate from the third account");
        var conflict=Guid.NewGuid();
        Write(a,"conflict",conflict,"one");
        var local=Write(b,"conflict",conflict,"two");
        check(links.Sync(all,true).Skipped>0 && File.ReadAllText(local)=="two","existing distinct file cannot be overwritten");
        links.Sync([a,b],true);
        check(!File.Exists(third) && File.Exists(FileFor(c,"new-project",added)) && !File.Exists(FileFor(a,"new-project",added)),
            "profile removal keeps its originals and detaches managed links in both directions");
        File.Delete(alias);
        File.WriteAllText(alias,"replacement");
        links.Sync(all,false);
        check(File.ReadAllText(alias)=="replacement" && File.ReadAllText(local)=="two" && File.ReadAllText(original).Contains("assistant") &&
            File.Exists(second) && File.Exists(other) && !File.Exists(FileFor(a,"project",otherId)),
            "turning sharing off preserves originals, collisions and replaced names");
        var orphan=Guid.NewGuid();
        var source=Write(a,"orphan",orphan,"last copy");
        links.Sync([a,b],true);
        File.Delete(source);
        links.Sync([a,b],false);
        check(File.ReadAllText(FileFor(b,"orphan",orphan))=="last copy","do not unlink the last surviving name");
    }
}

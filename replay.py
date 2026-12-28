# Realistic scenario. Replays the most frequent real statements against a temporary physical copy.
# Production receives only catalog reads and one rate-limited base backup. No statement text or value is reported.
import bisect, collections, ctypes, math, multiprocessing, random, re, select, signal, socket, struct, uuid

PORT="55481"
CLIENTS=16
KEEP=8

class Refused(Exception):
    """A reason that the desktop app can explain."""

class SqlError(Exception):
    def __init__(self,fields):
        self.code=fields.get("C","")
        self.message=fields.get("M","")
        self.position=int(fields.get("P","0") or 0)
        super().__init__(self.code)

class Db:
    """Small PostgreSQL protocol 3 client. Local trusted socket, text values."""
    def __init__(self,user,database):
        self.sock=socket.socket(socket.AF_UNIX)
        self.sock.settimeout(30)
        self.sock.connect(env["PGHOST"]+"/.s.PGSQL."+PORT)
        body=struct.pack("!i",196608)+b"".join(x.encode()+b"\0" for x in ("user",user,"database",database,"application_name","replay"))+b"\0"
        self.sock.sendall(struct.pack("!i",len(body)+4)+body)
        self.data=b""
        self.finish()

    def finish(self,rows=None,types=None):
        count=0
        error=None
        data,at=self.data,0
        while True:
            while len(data)-at<5 or len(data)-at<1+int.from_bytes(data[at+1:at+5],"big"):
                chunk=self.sock.recv(262144)
                if not chunk:raise ConnectionError()
                data,at=data[at:]+chunk,0
            tag=data[at]
            size=int.from_bytes(data[at+1:at+5],"big")
            if tag==68:
                count+=1
                if rows is not None:
                    row,p=[],at+7
                    for _ in range(int.from_bytes(data[at+5:at+7],"big")):
                        length=struct.unpack_from("!i",data,p)[0]
                        p+=4
                        if length<0:row.append(None)
                        else:
                            row.append(data[p:p+length].decode("utf-8","replace"))
                            p+=length
                    rows.append(row)
            elif tag==69 and error is None:
                error=SqlError({x[:1].decode():x[1:].decode("utf-8","replace") for x in data[at+5:at+1+size].split(b"\0") if x})
            elif tag==116 and types is not None:
                types.extend(struct.unpack_from("!%dI"%int.from_bytes(data[at+5:at+7],"big"),data,at+7))
            at+=1+size
            if tag==90:
                self.data=data[at:]
                break
        if error:raise error
        return count

    @staticmethod
    def message(tag,body):
        return tag+struct.pack("!i",len(body)+4)+body

    def query(self,text):
        self.sock.sendall(self.message(b"Q",text.encode()+b"\0"))
        rows=[]
        self.finish(rows)
        return rows

    def prepare(self,name,text):
        key=name.encode()+b"\0"
        self.sock.sendall(self.message(b"C",b"S"+key)+self.message(b"P",key+text.encode()+b"\0\0\0")+
                          self.message(b"D",b"S"+key)+self.message(b"S",b""))
        types=[]
        self.finish(None,types)
        return types

    def execute(self,name,values):
        parts=[b"\0"+name.encode()+b"\0\0\0",struct.pack("!h",len(values))]
        for value in values:
            if value is None:parts.append(b"\xff\xff\xff\xff")
            else:
                raw=value.encode()
                parts.append(struct.pack("!i",len(raw))+raw)
        parts.append(b"\0\0")
        self.sock.sendall(self.message(b"B",b"".join(parts))+self.message(b"E",b"\0\0\0\0\0")+self.message(b"S",b""))
        return self.finish()

    def close(self):
        self.sock.close()

# ---- Statement analysis ----

TOKEN=re.compile(r"""(?P<space>\s+|--[^\n]*|/\*.*?\*/)|(?P<param>\$\d+)|(?P<string>[eE]?'(?:[^']|'')*'|(?P<dollar>\$\w*\$).*?(?P=dollar))
|(?P<quoted>"(?:[^"]|"")*")|(?P<word>[^\W\d][\w$]*)|(?P<number>\d+(?:\.\d+)?)|(?P<cast>::)|(?P<op>[-+*/<>=~!@\#%^&|`?:]+)|(?P<other>.)""",re.S|re.X)
TYPED={"interval","date","timestamp","timestamptz","time","timetz"}
WRAPPERS={"any","all","some","lower","upper","coalesce","nullif","trim","btrim","unnest","array","cast","not","distinct","from","is"}
COMPARE={"=","<>","!=","<",">","<=",">=","~","~*","@>","<@","&&","%","<->","<=>","||"}
WORDS=set("select from where and or not on join left right full inner outer cross lateral group order by having limit offset union all except "
          "intersect as set values returning using when then else end case into only for with natural window fetch do conflict default".split())
GUESSES=("int","text","float8","timestamptz","interval","jsonb","uuid","text[]","bool","date")

NAMES={"int":"integer","float8":"double precision","timestamptz":"timestamp with time zone","bool":"boolean"}

class Token:
    __slots__=("kind","text","number","at")
    def __init__(self,kind,text,number=0):
        self.kind,self.text,self.number,self.at=kind,text,number,0
    @property
    def name(self):
        if self.kind=="word":return self.text.lower()
        if self.kind=="quoted":return self.text[1:-1].replace('""','"')
        return ""

class Statement:
    def __init__(self,text):
        found=[]
        for m in TOKEN.finditer(text):
            if m.lastgroup=="dollar" or m.group("dollar"):kind="string"
            else:kind=m.lastgroup
            if kind=="space":continue
            found.append(Token(kind,m.group(),int(m.group()[1:]) if kind=="param" else 0))
        self.tokens=found
        self.casts={}
        self.typed()
        self.renumber()

    def renumber(self):
        order={}
        for t in self.tokens:
            if t.kind=="param":t.number=order.setdefault(t.number,len(order)+1)
        self.casts={order[n]:kind for n,kind in self.casts.items() if n in order}

    def unify(self):
        """GROUP BY repeats an expression from the output list, but its constants kept their text or received other numbers."""
        tokens,changed=self.tokens,False
        same=lambda a,b:a.kind==b.kind and (a.kind=="param" or a.text.lower()==b.text.lower()) or a.kind=="param" and b.kind in ("string","number")
        for i,t in enumerate(tokens[:-2]):
            if t.name!="group" or tokens[i+1].name!="by":continue
            start=j=i+2
            depth=0
            while j<=len(tokens):
                x=tokens[j] if j<len(tokens) else None
                if x is None or depth==0 and (x.text in (",",")",";") or x.name in WORDS and x.name not in ("case","when","then","else","end","and","or","not","distinct","from")):
                    part=tokens[start:j]
                    if len(part)>1 and any(y.kind in ("param","string","number") for y in part) and any(y.kind=="word" for y in part):
                        for k in range(len(tokens)-len(part)):
                            if k!=start and all(same(a,b) for a,b in zip(tokens[k:k+len(part)],part)):
                                for a,b in zip(tokens[k:k+len(part)],part):
                                    if a.kind=="param" and b.kind!="param":a.kind,a.text,changed=b.kind,b.text,True
                                    elif a.kind=="param" and a.number!=b.number:a.number,changed=b.number,True
                    if x is None or x.text!=",":break
                    start=j+1
                elif x.text=="(":depth+=1
                elif x.text==")":depth-=1
                j+=1
        self.renumber()
        return changed

    def typed(self):
        """Constants with syntax that accepts only a literal: INTERVAL $1, EXTRACT($1 FROM ...)."""
        tokens,i=self.tokens,0
        while i<len(tokens):
            t=tokens[i]
            if t.kind=="param" and i:
                j=i-1
                if [x.name for x in tokens[max(0,i-3):i]] in (["with","time","zone"],["without","time","zone"]) and i>=4:j=i-4
                if tokens[j].kind=="word" and tokens[j].name in TYPED and (j==0 or tokens[j-1].kind!="cast"):
                    kind=tokens[j].name+("tz" if j<i-1 and tokens[i-3].name=="with" else "")
                    self.casts[t.number]=kind
                    del tokens[j:i]
                    i=j
                    # INTERVAL $1 DAY
                    if i+1<len(tokens) and tokens[i+1].name in ("year","month","day","hour","minute","second"):del tokens[i+1]
                elif i>1 and tokens[i-1].text=="(" and tokens[i-2].name=="extract":
                    tokens[i]=Token("word","epoch")
            i+=1

    def text(self):
        out,at=[],0
        for t in self.tokens:
            t.at=at+1
            part=t.text
            if t.kind=="param":
                part="$"+str(t.number)
                kind=self.casts.get(t.number)
                if kind:part="("+part+"::"+kind+")"
            out.append(part)
            at+=len(part)+1
        return " ".join(out)

    def aliases(self):
        """Output names of bare parameters: $1 AS name, $1 name, CASE ... THEN $1 ... END AS name."""
        found={}
        tokens=self.tokens
        def label(i):
            if i<len(tokens) and tokens[i].name=="as":i+=1
            return tokens[i].name if i<len(tokens) and tokens[i].name not in WORDS else ""
        for i,t in enumerate(tokens):
            if t.kind=="param" and i and (tokens[i-1].text=="," or tokens[i-1].name=="select") and label(i+1):
                found.setdefault(label(i+1),set()).add(t.number)
            elif t.name=="end" and label(i+1):
                depth,j,numbers=1,i-1,set()
                while j>0 and depth:
                    if tokens[j].name=="end":depth+=1
                    elif tokens[j].name=="case":depth-=1
                    elif depth==1 and tokens[j].kind=="param" and tokens[j-1].name in ("then","else") and tokens[j+1].name in ("when","else","end"):numbers.add(tokens[j].number)
                    j-=1
                if numbers:found.setdefault(label(i+1),set()).update(numbers)
        return found

    def token_at(self,position):
        low=0
        for i,t in enumerate(self.tokens):
            if t.at<=position:low=i
            else:break
        return low

def resolve(db,statement,name):
    """Let PostgreSQL infer parameter types. Add casts only where inference is ambiguous."""
    budget=160
    deadline=time.monotonic()+12
    def attempt():
        nonlocal budget
        budget-=1
        try:
            return db.prepare(name,statement.text()),None
        except SqlError as e:
            return None,e
    types,error=attempt()
    while error is not None:
        if budget<=0 or cancel.is_set():raise error
        m=re.search(r"parameter \$(\d+)",error.message)
        if error.code in ("42P18","42P08") and m and int(m.group(1)) not in statement.casts and time.monotonic()<deadline:
            budget+=1
            statement.casts[int(m.group(1))]="text"
            types,error=attempt()
            continue
        if error.code=="42803" and statement.unify():
            types,error=attempt()
            continue
        if not error.position:raise error
        place=statement.token_at(error.position)
        near=sorted((i for i,t in enumerate(statement.tokens) if t.kind=="param" and abs(i-place)<60),
                    key=lambda i:i-place if i>=place else (place-i)*2)[:6]
        hints=[x for x in re.findall(r"(?:must be type|type|types|and) ([a-z][a-z ]*?(?:\[\])?)(?= but| and| cannot|$|,)",error.message) if x not in ("unknown","text","record")]
        progress=False
        tried=set()
        for i in near:
            number=statement.tokens[i].number
            if number in tried:continue
            tried.add(number)
            before=statement.casts.get(number)
            for guess in dict.fromkeys(hints+list(GUESSES)):
                if guess==before or budget<=0:continue
                statement.casts[number]=guess
                types,found=attempt()
                spot=statement.token_at(found.position) if found and found.position else -1
                # A later error is progress, unless this cast caused it.
                if found is None or found.code in ("42P18","42P08") or found.code=="42803"!=error.code or spot>place and not (abs(spot-i)<=3 and NAMES.get(guess,guess) in found.message):
                    error,progress=found,True
                    break
            if progress:break
            if before is None:statement.casts.pop(number,None)
            else:statement.casts[number]=before
        if not progress:
            # The untyped value can sit behind an alias: in another UNION branch, a CTE column or a CASE.
            saved=dict(statement.casts)
            for name,numbers in statement.aliases().items():
                for guess in dict.fromkeys(hints+["int","bool"]):
                    if budget<=0:break
                    statement.casts.update((n,guess) for n in numbers if saved.get(n,"text")=="text")
                    types,found=attempt()
                    if found is None or found.message!=error.message and (not found.position or statement.token_at(found.position)>=place):
                        error,progress=found,True
                        break
                    statement.casts=dict(saved)
                if progress:break
        if not progress:raise error
    return types

class Catalog:
    def __init__(self,db):
        self.types={int(a):dict(name=b,category=c,element=int(d),kind=e,base=int(f)) for a,b,c,d,e,f in db.query(
            "SELECT oid,typname,typcategory,typelem,typtype,typbasetype FROM pg_type")}
        self.enums=collections.defaultdict(list)
        for a,b in db.query("SELECT enumtypid,enumlabel FROM pg_enum ORDER BY enumsortorder"):self.enums[int(a)].append(b)
        self.tables={}
        self.by_name=collections.defaultdict(list)
        self.by_column=collections.defaultdict(list)
        for oid,schema,table,size,column,kind in db.query("""SELECT c.oid,quote_ident(n.nspname),c.relname,CASE WHEN c.reltuples<0 THEN 1 ELSE c.reltuples END::bigint,a.attname,a.atttypid
            FROM pg_class c JOIN pg_namespace n ON n.oid=c.relnamespace JOIN pg_attribute a ON a.attrelid=c.oid AND a.attnum>0 AND NOT a.attisdropped
            WHERE c.relkind IN ('r','p','m') AND n.nspname NOT IN ('pg_catalog','information_schema') AND n.nspname NOT LIKE 'pg_%'"""):
            if oid not in self.tables:
                self.tables[oid]=dict(name=table,path=schema+"."+quote(table),size=int(size),columns={},unique=set())
                self.by_name[table].append(oid)
            self.tables[oid]["columns"][column]=int(kind)
            self.by_column[column].append(oid)
        for oid,column in db.query("""SELECT i.indrelid,a.attname FROM pg_index i JOIN pg_attribute a ON a.attrelid=i.indrelid AND a.attnum=ANY(i.indkey)
            WHERE i.indisunique AND i.indnkeyatts=1"""):
            if oid in self.tables:self.tables[oid]["unique"].add(column)
        self.functions=collections.defaultdict(list)
        for name,names,count,body in db.query("""SELECT proname,coalesce(to_json(proargnames)::text,'[]'),pronargs,CASE WHEN octet_length(prosrc)<200000 THEN prosrc ELSE '' END FROM pg_proc p JOIN pg_namespace n ON n.oid=p.pronamespace
            WHERE n.nspname NOT IN ('pg_catalog','information_schema')"""):
            self.functions[name].append((json.loads(names),int(count),body))
        self.arguments={}
        self.pools={}

    def base(self,oid):
        kind=self.types.get(oid)
        while kind and kind["kind"]=="d":
            oid=kind["base"]
            kind=self.types.get(oid)
        return oid,kind or dict(name="text",category="S",element=0,kind="b",base=0)

    def fits(self,column,wanted):
        """Same type family, or an array of it."""
        _,a=self.base(column)
        _,b=self.base(wanted)
        if b["category"]=="A" and a["category"]!="A":_,b=self.base(b["element"])
        return a["name"]==b["name"] or a["category"]==b["category"] and a["category"] in "SND"

    def argument(self,name,place,depth=0):
        """Column behind a function argument: its own name, or the column that the body compares it with."""
        key=(name,place)
        if key in self.arguments:return self.arguments[key]
        self.arguments[key]=""
        found=""
        for names,count,body in self.functions.get(name,()):
            if count<=place:continue
            label=names[place] if place<len(names) and names[place] else ""
            used="|".join(re.escape(x) for x in (label,"$%d"%(place+1)) if x)
            used=r"(?:"+re.escape(name)+r"\.)?(?:"+used+r")(?![\w$])"
            columns=[x for x in re.findall(r"(\w+)(?:::\w+)?\s*(?:=|>=|<=|<>|<|>)\s*(?:ANY\s*\(\s*)?"+used,body,re.I)+re.findall(r"(?<![\w$.])"+used+r"\s*(?:=|>=|<=|<>|<|>)\s*(?:\w+\.)?(\w+)(?!\s*\()",body,re.I) if x in self.by_column]
            if columns:
                found=collections.Counter(columns).most_common(1)[0][0]
                break
            if depth<3:
                # Passed on to another function in the same position list.
                for m in re.finditer(r"(\w+)\s*\(([^()]*?)(?<![\w$.])"+used,body,re.I):
                    if m.group(1) in self.functions and m.group(1)!=name:
                        found=self.argument(m.group(1),m.group(2).count(","),depth+1)
                        if found:break
            if found:break
            if label:
                found=plain(label)
                if found not in self.by_column and found+"_id" in self.by_column:found+="_id"
        self.arguments[key]=found
        return found

    def rows(self,db,oid,columns,match=None):
        table=self.tables[oid]
        fields=",".join("CASE WHEN octet_length("+quote(c)+"::text)<20000 THEN "+quote(c)+"::text END" for c in columns)
        if match:
            text="SELECT %s FROM %s WHERE %s::text=%s LIMIT 20"%(fields,table["path"],quote(match[0]),literal(match[1]))
            kind=self.base(table["columns"][match[0]])[1]
            if kind["category"] in "NU" or kind["name"] in ("text","varchar"):text=text.replace("::text="," = ",1) if kind["name"]!="varchar" else text
            try:
                return [dict(zip(columns,x)) for x in db.query(text)]
            except SqlError:
                return []
        key=(oid,tuple(columns))
        if key not in self.pools:
            sample=" TABLESAMPLE SYSTEM (%f)"%max(0.0001,min(100,60000*100/table["size"])) if table["size"]>60000 else ""
            try:
                self.pools[key]=[dict(zip(columns,x)) for x in db.query("SELECT "+fields+" FROM "+table["path"]+sample+" ORDER BY random() LIMIT 200")]
            except SqlError:
                self.pools[key]=[]
        return self.pools[key]

def quote(name):
    return '"'+name.replace('"','""')+'"'

def literal(value):
    return "'"+value.replace("'","''")+"'" if "\\" not in value else "E'"+value.replace("\\","\\\\").replace("'","''")+"'"

def plain(name):
    return re.sub(r"^(?:p|in|arg|param|v|i)?_+","",name)

class Binding:
    """Where a parameter value comes from: a column of a real row, a role such as LIMIT, or a typed default."""
    __slots__=("kind","table","column","names","type")
    def __init__(self,kind):
        self.kind=kind
        self.table=None
        self.column=""
        self.type=0

def analyse(statement,types,catalog):
    tokens=statement.tokens
    aliases,mentioned={},[]
    for i,t in enumerate(tokens):
        if t.name in ("from","join","update","into","using") or t.text=="," :
            j=i+1
            if j<len(tokens) and tokens[j].name=="only":j+=1
            if j>=len(tokens) or not tokens[j].name or tokens[j].name in WORDS:continue
            name=tokens[j].name
            if j+2<len(tokens) and tokens[j+1].text=="." and tokens[j+2].name:
                j+=2
                name=tokens[j].name
            if name not in catalog.by_name or (t.text=="," and j+1<len(tokens) and tokens[j+1].text in (".","(","=")):continue
            oid=max(catalog.by_name[name],key=lambda x:catalog.tables[x]["size"])
            if t.text!=",":mentioned.append(oid)
            aliases.setdefault(name,oid)
            if t.text==",":continue
            j+=1
            if j<len(tokens) and tokens[j].name=="as":j+=1
            if j<len(tokens) and tokens[j].name and tokens[j].name not in WORDS:aliases[tokens[j].name]=oid
    opening,stack=[-1]*len(tokens),[]
    for i,t in enumerate(tokens):
        opening[i]=stack[-1] if stack else -1
        if t.text in ("(","["):stack.append(i)
        elif t.text in (")","]") and stack:opening[i]=stack.pop()
    inserts={}
    for i,t in enumerate(tokens):
        if t.name=="into" and i and tokens[i-1].name=="insert":
            j=i+1
            while j<len(tokens) and (tokens[j].name and tokens[j].name not in WORDS or tokens[j].text=="."):
                j+=1
                if tokens[j-1].name and j<len(tokens) and tokens[j].text!=".":break
            table=aliases.get(tokens[j-1].name)
            if j<len(tokens) and tokens[j].name=="as":j+=2
            if j<len(tokens) and tokens[j].text=="(" and table:
                columns,k=[],j+1
                while k<len(tokens) and tokens[k].text!=")":
                    if tokens[k].name:columns.append(tokens[k].name)
                    k+=1
                inserts[k+1]=(table,columns)
    def index_in(start,i):
        """Comma position inside the list that starts after token start."""
        return sum(1 for k in range(start+1,i) if tokens[k].text=="," and opening[k]==opening[i])
    def column(i,backwards):
        """Column reference that ends (or starts) at token i."""
        if backwards:
            while i>1 and tokens[i-1].kind=="cast":i-=2
            if i>=0 and tokens[i].text==")" and opening[i]>=1:
                if tokens[opening[i]-1].name in ("coalesce","nullif"):return column(opening[i]+1,False)
                if tokens[opening[i]-1].name in WRAPPERS:i-=1
            if i<0 or not tokens[i].name or tokens[i].name in WORDS:return None
            owner=tokens[i-2].name if i>1 and tokens[i-1].text=="." else ""
        else:
            while i<len(tokens) and (tokens[i].text=="(" or tokens[i].name in WRAPPERS):i+=1
            if i>=len(tokens) or not tokens[i].name or tokens[i].name in WORDS:return None
            owner=""
            if i+2<len(tokens) and tokens[i+1].text=="." and tokens[i+2].name:
                owner=tokens[i].name
                i+=2
            if i+1<len(tokens) and tokens[i+1].text=="(":return None
        return owner,tokens[i].name
    result=[Binding("default") for _ in types]
    for binding,kind in zip(result,types):binding.type=kind
    for i,t in enumerate(tokens):
        if t.kind!="param":continue
        b=result[t.number-1]
        if b.column or b.kind=="limit":continue
        found=None
        j=i-1
        while j>0 and (tokens[j].text in ("(","[") and tokens[j-1].name in WRAPPERS or tokens[j].name in WRAPPERS):j-=1
        before=tokens[j] if j>=0 else None
        after=i+1
        while after+1<len(tokens) and tokens[after].kind=="cast":after+=2 if tokens[after+1].name!="timestamp" else 2
        while after+1<len(tokens) and tokens[after].text=="[" :after+=2
        if before is None:continue
        if before.name in ("limit","offset"):
            b.kind="limit"
            b.column=before.name
            continue
        if before.kind=="op" and before.text in ("->","->>","#>","#>>","?"):
            found=column(j-1,True)
            if found:b.kind="key"
        elif before.kind=="op" and before.text in COMPARE:
            found=column(j-1,True)
        elif before.name in ("like","ilike","similar"):
            k=j-1
            if tokens[k].name=="not":k-=1
            found=column(k,True)
            if found:b.kind="like"
        elif before.name=="between":found=column(j-1,True)
        elif before.name=="and" and j>2 and tokens[j-1].kind=="param" and tokens[j-2].name=="between":found=column(j-3,True)
        elif before.kind=="op" and before.text=="=>":
            head=tokens[opening[i]-1].name if opening[i]>0 else ""
            place=next((names.index(tokens[j-1].name) for names,_,_ in catalog.functions.get(head,()) if tokens[j-1].name in names),None)
            found=("",(catalog.argument(head,place) if place is not None else "") or plain(tokens[j-1].name))
        if found is None and after<len(tokens) and tokens[after].text==")" and tokens[after].text and after+1<len(tokens) and tokens[after+1].kind=="op" and tokens[after+1].text in COMPARE:
            found=column(after+2,False)
        if found is None and after+1<len(tokens) and tokens[after].kind=="op" and tokens[after].text in COMPARE:
            found=column(after+1,False)
        if found is None and after+1<len(tokens) and tokens[after].name=="as" and tokens[after+1].name:
            found=("",plain(tokens[after+1].name))
        if found is None:
            start=opening[i]
            head=tokens[start-1] if start>0 else None
            if start in inserts or head and (head.name=="values" or head.text=="," and tokens[start].text=="("):
                place=max((k for k in inserts if k<=start),default=None)
                if place is not None and (head.name!="," or True):
                    table,columns=inserts[place]
                    n=index_in(start,i)
                    if n<len(columns):
                        found=("",columns[n])
                        b.table=table
                        if columns[n] in catalog.tables[table]["unique"]:b.kind="fresh"
            elif head is not None and head.name=="in":found=column(start-2-(tokens[start-2].name=="not"),True)
            elif head is not None and head.name in ("coalesce","nullif"):found=column(start+1,False)
            elif head is not None and head.name in catalog.functions:
                n=index_in(start,i)
                name=catalog.argument(head.name,n)
                if name:found=("",name)
        if found is None:
            place=max((k for k in inserts if k<=i and tokens[k].name=="select" and opening[k]==opening[i]),default=None)
            if place is not None and not any(tokens[k].name in ("from","where") and opening[k]==opening[i] for k in range(place,i)):
                table,columns=inserts[place]
                n=index_in(place,i)
                if n<len(columns):
                    found=("",columns[n])
                    b.table=table
                    if columns[n] in catalog.tables[table]["unique"]:b.kind="fresh"
        if found is None:continue
        owner,b.column=found
        if b.kind=="default":b.kind="column"
        if b.table is None and owner in aliases and b.column in catalog.tables[aliases[owner]]["columns"]:b.table=aliases[owner]
    for b in result:
        # An expression such as now() + $1 is not the column value itself.
        if b.table and b.kind in ("column","fresh") and not catalog.fits(catalog.tables[b.table]["columns"][b.column],b.type):b.kind,b.column,b.table="default","",None
    # Assign unqualified names to the table that explains most of them.
    def usable(oid,b):
        known=catalog.tables[oid]["columns"].get(b.column)
        return known is not None and (b.kind in ("key","like") or catalog.fits(known,b.type))
    while True:
        open_=[b for b in result if b.column and b.kind!="limit" and b.table is None]
        if not open_:break
        score={}
        for b in open_:
            for oid in catalog.by_column.get(b.column,()):
                if usable(oid,b):score[oid]=score.get(oid,0)+1
            if b.column.endswith("_id"):
                stem=b.column[:-3]
                for name in (stem,stem+"s",stem+"es",stem[:-1]+"ies"):
                    for oid in catalog.by_name.get(name,()):
                        if "id" in catalog.tables[oid]["columns"] and catalog.fits(catalog.tables[oid]["columns"]["id"],b.type):score.setdefault(oid,0.5)
        score={oid:n for oid,n in score.items() if catalog.tables[oid]["size"]>0 or oid in mentioned}
        if not score:
            for b in open_:b.kind,b.column="default",""
            break
        best=max(score,key=lambda oid:(oid in mentioned,score[oid],catalog.tables[oid]["size"]))
        for b in open_:
            if usable(best,b):b.table=best
            elif b.column.endswith("_id") and score[best]==0.5 and "id" in catalog.tables[best]["columns"] and catalog.tables[best]["name"].startswith(b.column[:-4]):
                b.table,b.column=best,"id"
        if all(b.table is None for b in open_):
            for b in open_:b.kind,b.column="default",""
            break
    return result

def default(catalog,oid,rng):
    oid,kind=catalog.base(oid)
    name,category=kind["name"],kind["category"]
    if catalog.enums.get(oid):return rng.choice(catalog.enums[oid])
    if category=="A":return "{}"
    if category=="B":return rng.choice(("true","false"))
    if category=="N":return str(rng.choice((0,1,1,2,7,10,30,100)))
    if name=="date":return time.strftime("%Y-%m-%d",time.gmtime(time.time()-rng.choice((0,0,1,7,30))*86400))
    if category=="D":
        moment=time.gmtime(time.time()-rng.choice((0,.04,1,7,30))*86400)
        return time.strftime("%H:%M:%S" if name.startswith("time") and "stamp" not in name else "%Y-%m-%d %H:%M:%S",moment)
    if category=="T":return rng.choice(("1 minute","1 hour","1 day","7 days","30 days"))
    if name=="uuid":return str(uuid.UUID(int=rng.getrandbits(128),version=4))
    if name in ("json","jsonb"):return rng.choice(("{}","[]"))
    if name=="bytea":return "\\x"
    if category=="S":return rng.choice(("","a","1","day","UTC"))
    return None

def fresh(catalog,oid,sample,rng):
    _,kind=catalog.base(oid)
    if kind["name"]=="uuid":return str(uuid.UUID(int=rng.getrandbits(128),version=4))
    if kind["category"]=="N":return str(rng.randrange(1<<28,1<<31) if kind["name"]!="int2" else rng.randrange(1<<14))
    if kind["category"]=="S":return (sample or "")[:8]+"%016x"%rng.getrandbits(64)
    return sample

def candidate(db,catalog,bindings,rng):
    """One correlated set of values from real rows. Returns values and the parameters to regenerate for every call."""
    values=[None]*len(bindings)
    chosen={}
    needed=collections.OrderedDict()
    for b in bindings:
        if b.table:needed.setdefault(b.table,set()).add(b.column)
    for oid in sorted(needed,key=lambda x:-len(needed[x])):
        table=catalog.tables[oid]
        links=[c for c in table["columns"] if c.endswith("_id") or c=="id"]
        columns=sorted(needed[oid]|set(links[:6]))
        rows=[]
        for known,row in chosen.items():
            stem=catalog.tables[known]["name"].rstrip("s")
            for c,value in row.items():
                if value is None:continue
                target=c if c!="id" and c in table["columns"] else stem+"_id" if c=="id" and stem+"_id" in table["columns"] else None
                if target is None and c.endswith("_id") and table["name"].rstrip("s")==c[:-3] and "id" in table["columns"]:target="id"
                if target:
                    rows=catalog.rows(db,oid,columns,(target,value))
                    if rows:break
            if rows:break
        rows=rows or catalog.rows(db,oid,columns)
        chosen[oid]=rng.choice(rows) if rows else {}
    renew=[]
    for n,b in enumerate(bindings):
        if b.kind=="limit":
            values[n]=rng.choice(("20","50","100","10")) if b.column=="limit" else "0"
            continue
        sample=chosen.get(b.table,{}).get(b.column) if b.table else None
        if b.kind=="fresh":
            renew.append(n)
            values[n]=fresh(catalog,b.type,sample,rng)
            continue
        kind=catalog.base(b.type)[1]
        if b.kind=="key" and sample:
            try:
                keys=json.loads(sample)
                sample=rng.choice(list(keys)) if isinstance(keys,dict) and keys else None
            except ValueError:sample=None
            if sample and kind["category"]=="A":sample='{"'+sample.replace("\\","\\\\").replace('"','\\"')+'"}'
        elif b.kind=="like" and sample:
            start=rng.randrange(max(1,len(sample)-3))
            sample="%"+re.sub(r"[%_\\]","",sample[start:start+rng.choice((2,3,4))])+"%"
        elif sample is not None and kind["category"]=="A" and catalog.base(catalog.tables[b.table]["columns"][b.column])[1]["category"]!="A":
            pool=catalog.rows(db,b.table,[b.column])
            items=[sample]+[x[b.column] for x in rng.sample(pool,min(len(pool),rng.randrange(5))) if x[b.column] is not None]
            sample="{"+",".join('"'+x.replace("\\","\\\\").replace('"','\\"')+'"' for x in items)+"}"
        if sample is None and b.table and rng.random()<.5:
            pool=[x for x in catalog.rows(db,b.table,[b.column]) if x[b.column] is not None] if b.kind=="column" else []
            if pool and kind["category"]!="A":sample=rng.choice(pool)[b.column]
        values[n]=sample if sample is not None else default(catalog,b.type,rng)
    return values,renew

class Action:
    __slots__=("role","text","calls","total","mean","rows","kind","variants","renew","cost","types")

# ---- Production reads ----

SETTINGS=re.compile(r"(?:work_mem|maintenance_work_mem|hash_mem_multiplier|effective_cache_size|effective_io_concurrency|maintenance_io_concurrency|random_page_cost|seq_page_cost|"
    r"cpu_\w+_cost|parallel_\w+_cost|min_parallel_\w+|max_parallel_\w+|max_worker_processes|jit\w*|enable_\w+|geqo\w*|join_collapse_limit|from_collapse_limit|"
    r"default_statistics_target|plan_cache_mode|constraint_exclusion|cursor_tuple_fraction|synchronous_commit|fsync|full_page_writes|wal_compression|wal_buffers|wal_level|commit_delay|"
    r"commit_siblings|max_wal_size|min_wal_size|checkpoint_\w+|bgwriter_\w+|autovacuum\w*|vacuum_\w+|temp_buffers|TimeZone|DateStyle|IntervalStyle|search_path|row_security|"
    r"default_transaction_isolation|default_toast_compression|track_\w+|pg_stat_statements\.\w+|pg_trgm\.\w+|hnsw\.\w+|ivfflat\.\w+|xmloption|bytea_output|extra_float_digits)")
NETWORK=("dblink","http","pg_net","postgres_fdw","file_fdw","plsh","aws_s3","aws_lambda","aws_commons","wrappers","pgsql_http","redis_fdw","mysql_fdw","oracle_fdw","tds_fdw","mongo_fdw")

class Source:
    """The user's own psql access. Read-only transactions with short timeouts."""
    def __init__(self,options):
        self.prefix=options["prefix"]
        self.connection=options["connection"]
        self.database=options["database"]
    def read(self,text,limit=25):
        result=subprocess.run([*self.prefix,"psql","-XAtqw","-v","ON_ERROR_STOP=1",*self.connection,"-d",self.database],
            input="BEGIN READ ONLY; SET LOCAL statement_timeout='20s'; SET LOCAL lock_timeout='1s';\n/*drako-monitor*/ SELECT coalesce(json_agg(x),'[]') FROM ("+text+") x;\nCOMMIT;",
            text=True,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,timeout=limit,check=True,cwd="/tmp").stdout
        return json.loads(result)

def folded(text):
    return re.sub(r"^(?:\s+|--[^\n]*\n|/\*.*?\*/)+","",text,flags=re.S).lower()

def own(text):
    return text.lstrip().startswith("/*drako-monitor*/") or "pg_stat_statements" in text or "pg_stat_activity" in text or "pg_database_size(" in text or "pg_stat_user_tables" in text

def workload(source):
    schema=source.read("SELECT quote_ident(n.nspname) AS s FROM pg_extension e JOIN pg_namespace n ON n.oid=e.extnamespace WHERE extname='pg_stat_statements'")
    if not schema:raise Refused("statistics")
    try:
        rows=source.read("""SELECT r.rolname AS role,r.rolsuper AS super,s.calls,s.total_exec_time AS total,s.rows,s.query,
            extract(epoch FROM now()-i.stats_reset) AS seconds FROM %s.pg_stat_statements(true) s JOIN pg_roles r ON r.oid=s.userid
            CROSS JOIN %s.pg_stat_statements_info i
            WHERE s.dbid=(SELECT oid FROM pg_database WHERE datname=current_database()) AND s.toplevel"""%(schema[0]["s"],schema[0]["s"]))
    except subprocess.SubprocessError:
        raise Refused("statistics")
    usable=[]
    for row in rows:
        text=row["query"] or ""
        start=folded(text)
        if not re.match(r"(?:select|insert|update|delete|with|merge|\()",start) or own(text):continue
        if re.search(r"\bpg_(?:sleep\w*|terminate_backend|cancel_backend|advisory_lock\w*|reload_conf|switch_wal|create_\w+|drop_\w+|read_\w+|ls_\w+|logical_\w+|replication_\w+|start_\w+|stop_\w+|promote)\s*\(",start):continue
        if re.search(r"\b(?:dblink\w*|http_\w+|net\.\w+|cron\.\w+|lo_import|lo_export)\b",start):continue
        usable.append(row)
    # Maintenance usually runs as a superuser. Keep it only when the application itself uses that role.
    ordinary=[x for x in usable if not x["super"]]
    if sum(x["calls"] for x in ordinary)*2>=sum(x["calls"] for x in usable):usable=ordinary
    if not usable or sum(x["calls"] for x in usable)<200:raise Refused("history")
    top={x for x,_ in sorted(((role,sum(y["calls"] for y in usable if y["role"]==role)) for role in {y["role"] for y in usable}),key=lambda x:-x[1])[:4]}
    total=sum(x["total"] for x in usable)
    calls=sum(x["calls"] for x in usable)
    seconds=max(60,usable[0]["seconds"])
    picked={}
    for key,limit in (("total",220),("calls",120)):
        whole,sum_=total if key=="total" else calls,0
        for n,row in enumerate(sorted(usable,key=lambda x:-x[key])):
            if n>=limit or sum_>=.985*whole:break
            sum_+=row[key]
            if row["role"] in top:picked[id(row)]=row
    chosen=sorted(picked.values(),key=lambda x:-(x["total"]/max(total,1e-9)+x["calls"]/calls))
    return chosen,total,calls,seconds

# ---- Temporary copy ----

def dies_with_parent(number=signal.SIGQUIT):
    ctypes.CDLL(None).prctl(1,number)

def beat():
    if cancel.is_set():raise InterruptedError()
    if shutil.disk_usage(".").free<1024**3:raise Refused("space")

def copy_cluster(source,size):
    """Base backup through the user's own access. The archive is unpacked as the SSH user."""
    binary=str(bindir/"pg_basebackup")
    if not os.access(binary,os.X_OK):raise Refused("tools")
    os.mkdir("db",0o700)
    reader=subprocess.Popen([*source.prefix,binary,*source.connection,"-D","-","-Ft","-X","fetch","-c","fast","--max-rate=150M","--no-manifest","-w","-l","drako-monitor"],
        stdin=subprocess.DEVNULL,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL,cwd="/tmp")
    writer=subprocess.Popen(["tar","-x","-C","db","--no-same-owner"],stdin=subprocess.PIPE,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
    done=0
    tick=time.monotonic()
    try:
        while True:
            if select.select([reader.stdout],[],[],.1)[0]:
                block=os.read(reader.stdout.fileno(),1<<20)
                if not block:break
                writer.stdin.write(block)
                done+=len(block)
            if time.monotonic()>=tick:
                beat()
                emit("prepare",step="copy",percent=min(99,int(100*done/max(1,size))))
                snapshot(clients=0)
                tick=time.monotonic()+.25
        writer.stdin.close()
        if reader.wait(30) or writer.wait(60) or not Path("db/PG_VERSION").exists():raise Refused("copy")
    except BrokenPipeError:
        raise Refused("copy")
    finally:
        # The reader belongs to another user. It ends by itself when its output closes, and must be collected here:
        # an orphan could reach a database server that is the first process of its container.
        reader.stdout.close()
        try:
            writer.stdin.close()
        except OSError:pass
        for p in (reader,writer):
            try:
                p.wait(20)
            except subprocess.TimeoutExpired:
                try:
                    p.kill()
                    p.wait(5)
                except (PermissionError,subprocess.TimeoutExpired):pass

def start_copy(settings,extensions,superuser,database,roles):
    memory=int(re.search(r"MemAvailable:\s+(\d+)",Path("/proc/meminfo").read_text()).group(1))*1024
    lines=["listen_addresses=''","unix_socket_directories='%s'"%env["PGHOST"],"unix_socket_permissions=0700","port="+PORT,"max_connections=%d"%(CLIENTS*max(1,len(roles))+12),
        "huge_pages=off","archive_mode=off","max_logical_replication_workers=0","max_replication_slots=10","max_wal_senders=0","ssl=off","logging_collector=off",
        "recovery_init_sync_method=syncfs","log_min_messages=panic","log_min_error_statement=panic","log_statement=none","log_min_duration_statement=-1","lock_timeout=3000",
        "shared_preload_libraries='pg_stat_statements'","shared_buffers=%dMB"%(min(int(settings.pop("shared_buffers"))*8192,memory//4)>>20)]
    level=settings.get("wal_level","replica")
    settings["wal_level"]=level if level in ("replica","logical") else "replica"
    for name,value in settings.items():
        if SETTINGS.fullmatch(name):lines.append(name+"='"+value.replace("\\","\\\\").replace("'","''")+"'")
    Path("server.conf").write_text("\n".join(lines)+"\n")
    Path("hba.conf").write_text("local all all trust\n")
    Path("ident.conf").write_text("")
    Path("db/postgresql.auto.conf").write_text("")
    for name in ("standby.signal","recovery.signal","postmaster.pid"):
        if Path("db/"+name).exists():Path("db/"+name).unlink()
    server=subprocess.Popen([str(bindir/"postgres"),"-D","db","-c","config_file="+env["PGHOST"]+"/server.conf","-c","hba_file="+env["PGHOST"]+"/hba.conf","-c","ident_file="+env["PGHOST"]+"/ident.conf"],
        env=env,stdin=subprocess.DEVNULL,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,preexec_fn=dies_with_parent,start_new_session=True)
    try:
        deadline=time.monotonic()+120
        while True:
            beat()
            snapshot(clients=0)
            try:
                db=Db(superuser,database)
                break
            except (OSError,SqlError):
                if server.poll() is not None or time.monotonic()>deadline:raise Refused("start")
                time.sleep(.2)
        # The copy must not call out of the server.
        for name in extensions:
            if name in NETWORK or re.match(r"pl(?!pgsql)\w*u$",name):db.query("DROP EXTENSION IF EXISTS "+quote(name)+" CASCADE")
        for role in roles:db.query("ALTER ROLE "+quote(role)+" LOGIN CONNECTION LIMIT -1")
        return server,db
    except BaseException:
        stop_copy(server)
        raise

def stop_copy(server):
    if server.poll() is None:
        server.send_signal(signal.SIGQUIT)
        try:
            server.wait(10)
        except subprocess.TimeoutExpired:
            server.kill()
            server.wait()

# ---- Calibration ----

def calibrate(admin,rows,database):
    """Find values whose time and row count resemble production. Every trial is rolled back."""
    catalog=Catalog(admin)
    admin.query("SET statement_timeout='4s'")
    schema=admin.query("SELECT quote_ident(n.nspname) FROM pg_extension e JOIN pg_namespace n ON n.oid=e.extnamespace WHERE extname='pg_stat_statements'")[0][0]
    spent="SELECT coalesce(sum(total_exec_time),0) FROM "+schema+".pg_stat_statements WHERE toplevel AND userid=%s::regrole"
    sessions,actions={},[]
    rng=random.Random(20260101)
    deadline=time.monotonic()+60
    for number,row in enumerate(rows):
        if time.monotonic()>deadline:break
        beat()
        emit("prepare",step="learn",percent=int(100*number/len(rows)))
        snapshot(clients=0)
        role=row["role"]
        note=""
        try:
            if role not in sessions:
                sessions[role]=Db(role,database)
                sessions[role].query("SET statement_timeout='4s'")
            db=sessions[role]
            statement=Statement(row["query"].rstrip().rstrip(";"))
            types=resolve(db,statement,"q")
            bindings=analyse(statement,types,catalog)
            mean=max(.001,row["total"]/row["calls"])
            wanted=row["rows"]/row["calls"]
            tries=[]
            limit=1 if not types else 5 if mean>150 else 16
            begun=time.monotonic()
            writes=False
            for _ in range(limit):
                if time.monotonic()-begun>6 or cancel.is_set():break
                values,renew=candidate(admin,catalog,bindings,rng)
                db.query("BEGIN")
                try:
                    db.execute("q",values)
                    began=time.perf_counter()
                    try:
                        if not renew:db.query("SAVEPOINT again")
                        began=time.perf_counter()
                        found=db.execute("q",[fresh(catalog,types[n],v,rng) if n in renew else v for n,v in enumerate(values)])
                    except SqlError:
                        # A second identical change can conflict. The first one succeeded.
                        db.query("ROLLBACK TO again" if not renew else "ROLLBACK")
                        found=0
                    took=(time.perf_counter()-began)*1000
                    if db.query("SELECT pg_current_xact_id_if_assigned() IS NOT NULL")[0][0]=="t":writes=True
                    tries.append((abs(math.log((took+.05)/(mean+.05)))+.5*abs(math.log((found+1)/(wanted+1))),len(tries),values,renew))
                except SqlError as e:
                    note=e.code+" "+e.message
                finally:
                    db.query("ROLLBACK")
            if not tries:raise SqlError(dict(C="",M=note))
            tries.sort(key=lambda x:x[:2])
            kept=[x for x in tries[:KEEP] if x[0]<=tries[0][0]+.7]
            action=Action()
            action.role,action.text,action.types=role,statement.text(),types
            action.calls,action.total,action.mean=row["calls"],row["total"],mean
            action.kind=2 if writes else 0
            action.variants=[x[2] for x in kept]
            action.renew=kept[0][3]
            # Execution time from the copy's own counters, comparable with production.
            before=float(admin.query(spent%literal(quote(role)))[0][0])
            good=0
            for values in action.variants:
                db.query("BEGIN")
                try:
                    db.execute("q",values)
                    good+=1
                except SqlError:pass
                finally:db.query("ROLLBACK")
            after=float(admin.query(spent%literal(quote(role)))[0][0])
            action.cost=max(.001,(after-before)/max(1,good))
            actions.append(action)
            if os.environ.get("REPLAY_TRACE"):print("cost",number,action.calls,"real %.3f copy %.3f"%(mean,action.cost),"rows %.1f"%wanted,len(kept),action.text[:90].replace("\n"," "),file=sys.stderr,flush=True)
        except SqlError as e:
            note=note or e.code+" "+e.message
            detail(number,row,note)
        except ConnectionError:
            sessions.pop(role,None)
            detail(number,row,"connection")
    for db in sessions.values():db.close()
    return actions,catalog

def detail(number,row,note):
    # Local diagnosis only. The app discards this stream.
    if os.environ.get("REPLAY_TRACE"):print("skip",number,round(row["total"]),row["calls"],note,row["query"][:150].replace("\n"," "),file=sys.stderr,flush=True)

# ---- Load ----

RECORD=struct.Struct("=ddiB3x")

def client(index,actions,edges,catalog,database,commands,results,counter):
    """One pooled connection. Takes the next arrival from the shared queue."""
    dies_with_parent(signal.SIGKILL)
    signal.signal(signal.SIGTERM,signal.SIG_DFL)
    sessions={}
    for n,a in enumerate(actions):
        if a.role not in sessions:
            sessions[a.role]=Db(a.role,database)
            sessions[a.role].query("SET statement_timeout='8s'")
        sessions[a.role].prepare("a%d"%n,a.text)
    os.write(results,RECORD.pack(0,0,-1,0))
    own_rng=random.Random(os.urandom(8))
    with os.fdopen(commands) as orders:
        for line in orders:
            order=json.loads(line)
            rng=random.Random(order["seed"])
            start,seconds,rate,count=order["start"],order["seconds"],order["rate"],order["count"]
            moment,at=start,-1
            while True:
                with counter.get_lock():
                    turn=counter.value
                    counter.value=turn+1
                while at<turn:
                    at+=1
                    if rate:moment+=rng.expovariate(rate)
                    pick=rng.random()
                now=time.monotonic()
                if count:
                    if turn>=count:break
                elif rate:
                    if moment>start+seconds or now>start+seconds+2:break
                elif now>start+seconds:break
                if moment>now:time.sleep(moment-now)
                n=min(len(actions)-1,bisect.bisect(edges,pick))
                action=actions[n]
                values=own_rng.choice(action.variants)
                if action.renew:
                    values=list(values)
                    for k in action.renew:values[k]=fresh(catalog,action.types[k],values[k],own_rng)
                began=time.monotonic()
                failed=0
                try:
                    sessions[action.role].execute("a%d"%n,values)
                except SqlError:
                    failed=1
                done=time.monotonic()
                os.write(results,RECORD.pack(done,done-(moment if rate or count else began),n,failed))
            os.write(results,RECORD.pack(0,0,-1,0))
    os._exit(0)

class Pool:
    def __init__(self,actions,catalog,database):
        self.actions=actions
        total=sum(a.calls for a in actions)
        edges,sum_=[],0
        for a in actions:
            sum_+=a.calls/total
            edges.append(sum_)
        self.counter=multiprocessing.get_context("fork").Value("q",0)
        self.reader,writer=os.pipe()
        self.commands,self.children=[],[]
        self.data=b""
        for index in range(CLIENTS):
            incoming,outgoing=os.pipe()
            pid=os.fork()
            if not pid:
                try:
                    keep={0,1,2,incoming,writer}
                    for fd in map(int,os.listdir("/proc/self/fd")):
                        if fd not in keep:
                            try:os.close(fd)
                            except OSError:pass
                    client(index,actions,edges,catalog,database,incoming,writer,self.counter)
                except BaseException:
                    if os.environ.get("REPLAY_TRACE"):
                        import traceback
                        traceback.print_exc()
                finally:
                    os._exit(1)
            os.close(incoming)
            self.children.append(pid)
            self.commands.append(outgoing)
        os.close(writer)
        self.wait(lambda records:None,60)

    def wait(self,collect,limit):
        """Read finished actions until every client reports that it is idle."""
        idle=0
        deadline=time.monotonic()+limit
        tick=time.monotonic()+.1
        batch=[]
        while idle<CLIENTS:
            beat()
            if time.monotonic()>deadline:raise TimeoutError()
            if select.select([self.reader],[],[],max(0,tick-time.monotonic()))[0]:
                block=os.read(self.reader,1<<18)
                if not block:raise ConnectionError()
                self.data+=block
                whole=len(self.data)//RECORD.size*RECORD.size
                for record in RECORD.iter_unpack(self.data[:whole]):
                    if record[2]<0:idle+=1
                    else:batch.append(record)
                self.data=self.data[whole:]
                for pid in self.children:
                    if os.waitpid(pid,os.WNOHANG)[0]:
                        self.children.remove(pid)
                        raise ConnectionError()
            if time.monotonic()>=tick or idle==CLIENTS:
                collect(batch)
                batch=[]
                tick=time.monotonic()+.1

    def go(self,seconds=0,rate=0,count=0,collect=lambda records:None):
        with self.counter.get_lock():self.counter.value=0
        start=time.monotonic()+.05
        order=(json.dumps(dict(start=start,seconds=seconds,rate=rate,count=count,seed=random.getrandbits(48)))+"\n").encode()
        for fd in self.commands:os.write(fd,order)
        self.wait(collect,seconds+(90 if count else 20))
        return start

    def close(self):
        for pid in self.children:
            try:
                os.kill(pid,signal.SIGKILL)
                os.waitpid(pid,0)
            except (ProcessLookupError,ChildProcessError):pass

def measure(pool,admin,step,seconds,rate=0,count=0,unit=0):
    """One reported stage. unit converts actions per second into multiples of today's load."""
    burst=bool(count)
    emit("running",clients=step,burst=burst,factor=round(rate*unit,1) if rate else 0)
    blocks="SELECT blks_hit,blks_read FROM pg_stat_database WHERE datname=current_database()"
    before=[int(x) for x in admin.query(blocks)[0]]
    records=[]
    last=time.monotonic()
    def collect(batch):
        nonlocal last
        now=time.monotonic()
        records.extend(batch)
        extra={}
        if batch:
            slow=sorted(x[1] for x in batch)
            extra=dict(latency=slow[(len(slow)*95-1)//100]*1000)
        snapshot(clients=step,burst=burst,aps=len(batch)/max(.001,now-last),qps=len(batch)/max(.001,now-last),factor=round(len(batch)/max(.001,now-last)*unit,1),**extra)
        last=now
    start=pool.go(seconds,rate,count,collect)
    if not records or burst and len(records)!=count:raise RuntimeError()
    span=max(.001,max(x[0] for x in records)-start)
    if rate:span=max(span,seconds)
    breakdown=[]
    for kind in (0,2):
        times=sorted(x[1]*1000 for x in records if pool.actions[x[2]].kind==kind)
        if times:breakdown.append(dict(kind=kind,actions=len(times),mean=sum(times)/len(times),p95=times[(len(times)*95-1)//100],peak=times[-1]))
    times=sorted(x[1]*1000 for x in records)
    cache={}
    admin.query("SELECT pg_stat_clear_snapshot()")
    after=[int(x) for x in admin.query(blocks)[0]]
    hits,reads=after[0]-before[0],after[1]-before[1]
    if min(hits,reads)>=0 and hits+reads:cache=dict(benchHitPct=100*hits/(hits+reads),benchHits=hits,benchReads=reads)
    emit("stage",**cache,breakdown=breakdown,span=span,queries=len(records),burst=burst,clients=step,actions=len(records),aps=len(records)/span,qps=len(records)/span,
         factor=round(len(records)/span*unit,1),target=round(rate*unit,1),errors=sum(x[3] for x in records),
         mean=sum(times)/len(times),p95=times[(len(times)*95-1)//100],peak=times[-1])

def tidy(value):
    if value<=0:return value
    places=1-int(math.floor(math.log10(value)))
    return round(value,max(0,places)) if places>0 else float(round(value,places))

# @STALE@

def clears_copies():
    """True only when this server is known to empty the copy folder at every start. Any doubt means False."""
    import fnmatch, shlex
    def ask(*command):
        return subprocess.run(command,stdin=subprocess.DEVNULL,capture_output=True,text=True,timeout=10,check=True).stdout
    def unit(name,*fields):
        return dict(x.split("=",1) for x in ask("systemctl","show","-p",",".join(fields),name).splitlines() if "=" in x)
    try:
        # The folder must be on a disk: a copy in memory would exhaust the server.
        mounts={}
        for line in Path("/proc/self/mountinfo").read_text().splitlines():
            left,right=line.split(" - ",1)
            if left.split()[4] in ("/",COPIES):mounts[left.split()[4]]=right.split()[:2]
        kind,device=mounts.get(COPIES) or mounts["/"]
        if kind not in ("ext2","ext3","ext4","xfs","btrfs","f2fs","zfs") or device.startswith(("/dev/ram","/dev/zram")):return False
        # A mount that is configured but not active now would hide the copy after the next start.
        mount=unit("tmp.mount","LoadState","ActiveState")
        if mount["LoadState"] not in ("not-found","masked") and (mount["LoadState"]!="loaded" or mount["ActiveState"]!="active"):return False
        # The cleanup must have run at this start and must not be masked, detached or changed since.
        service=unit("systemd-tmpfiles-setup.service","LoadState","UnitFileState","ActiveState","Result","NeedDaemonReload","WantedBy","ExecStart")
        if any(service[k]!=v for k,v in dict(LoadState="loaded",ActiveState="active",Result="success",NeedDaemonReload="no").items()):return False
        if service["UnitFileState"] not in ("static","enabled") or "sysinit.target" not in service["WantedBy"].split():return False
        command=service["ExecStart"].split("argv[]=",1)[1].split(" ;",1)[0].split()
        excluded=[x.split("=",1)[1] for x in command if x.startswith("--exclude-prefix=")]
        extra=[x for x in command[1:] if x not in ("--create","--remove","--boot") and not x.startswith("--exclude-prefix=")]
        if "--remove" not in command or "--boot" not in command or extra or any((COPIES+"/").startswith(x.rstrip("/")+"/") for x in excluded):return False
        # systemd merges /etc, /run and /usr itself and leaves out masked files. The first line for a path wins.
        rule=None
        for line in ask("systemd-tmpfiles","--cat-config").splitlines():
            if not line.strip() or line.lstrip().startswith("#"):continue
            letters,path=shlex.split(line)[:2]
            path=path.rstrip("/")
            if letters[0] in "xX" and any(fnmatch.fnmatch(x,path) for x in (COPIES,COPIES+"/"+COPY_PREFIX+"x")):return False
            if path==COPIES and letters[0] in "dDvqQ" and rule is None:rule=letters[0]
        return rule=="D"
    except (OSError,ValueError,LookupError,subprocess.SubprocessError):return False

def replay():
    options=json.loads(sys.argv[4])
    # A database server that is the first process of its container adopts foreign children. Never copy from there.
    if Path("/proc/1/comm").read_text().strip() in ("postgres","postmaster"):raise Refused("copy")
    if not clears_copies():raise Refused("boot")
    size,seconds=int(sys.argv[2]),int(sys.argv[3])
    os.umask(0o077)
    os.nice(10)
    signal.signal(signal.SIGTERM,lambda *_:cancel.set())
    snapshot(clients=0)
    threading.Thread(target=watch,daemon=True).start()
    remove_stale()
    source=Source(options)
    emit("prepare",step="read",percent=0)
    rows,total,calls,period=workload(source)
    facts=source.read("""SELECT current_user AS superuser,(SELECT rolsuper OR rolreplication FROM pg_roles WHERE rolname=current_user) AS allowed,
        (SELECT rolname FROM pg_roles WHERE oid=10) AS owner,(SELECT count(*) FROM pg_tablespace) AS spaces,
        (SELECT sum(pg_database_size(oid)) FROM pg_database) AS size,(SELECT json_object_agg(name,setting) FROM pg_settings WHERE name='shared_buffers') AS buffers,
        (SELECT json_object_agg(name,current_setting(name)) FROM pg_settings WHERE source NOT IN ('default','override','client','session') OR name='wal_level') AS settings,
        (SELECT coalesce(json_agg(extname),'[]') FROM pg_extension) AS extensions""")[0]
    if not facts["allowed"]:raise Refused("access")
    if facts["spaces"]>2:raise Refused("tablespaces")
    cluster=int(facts["size"])
    if shutil.disk_usage(COPIES).free<cluster*1.3+4*1024**3:raise Refused("space")
    folder=tempfile.mkdtemp(prefix=COPY_PREFIX,dir=COPIES)
    # Removes the copy even when this process is killed.
    guard=subprocess.Popen(["sh","-c",'read -r x; sleep 3; rm -rf -- "$1"',"sh",folder],stdin=subprocess.PIPE,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,start_new_session=True,cwd="/tmp")
    server=admin=pool=None
    try:
        os.chdir(folder)
        env["PGHOST"]=folder
        env["HOME"]=folder
        copy_cluster(source,cluster)
        emit("prepare",step="start",percent=0)
        settings=dict(facts["settings"] or {},**facts["buffers"])
        roles=sorted({x["role"] for x in rows})
        server,admin=start_copy(settings,facts["extensions"],facts["owner"],options["database"],roles)
        actions,catalog=calibrate(admin,rows,options["database"])
        if not actions:raise Refused("workload")
        covered=sum(a.total for a in actions)
        # Today's database work per second, divided by the measured work of one average replayed action.
        work=total/period
        average=sum(a.calls*a.cost for a in actions)/sum(a.calls for a in actions)
        unit=average/work
        pool=Pool(actions,catalog,options["database"])
        emit("prepare",step="warm",percent=0)
        done=[]
        begun=pool.go(seconds=3,collect=done.extend)
        limit=len(done)/max(.5,max(x[0] for x in done)-begun)*unit
        first=10 if limit>=40 else 1 if limit>=2 else limit*.25
        third=limit*.7
        targets=[first,tidy(math.sqrt(first*third)),tidy(third)]
        emit("plan",coverage=round(100*covered/total,1),callCoverage=round(100*sum(a.calls for a in actions)/calls,1),statements=len(actions),
             today=calls/period,days=round(period/86400,1),copy=cluster)
        length=seconds//4
        for step,target in zip((1,4,8),targets):measure(pool,admin,step,length,rate=target/unit,unit=unit)
        measure(pool,admin,16,length,unit=unit)
        measure(pool,admin,16,0,count=size,unit=unit)
    finally:
        emit("prepare",step="clean",percent=0)
        if pool:pool.close()
        if admin:admin.close()
        if server:stop_copy(server)
        os.chdir("/tmp")
        shutil.rmtree(folder,ignore_errors=True)
        if os.path.exists(folder):
            subprocess.run(["rm","-rf","--",folder],stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
        guard.stdin.close()

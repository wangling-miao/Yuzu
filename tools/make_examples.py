"""Generate two original neutral test rigs from analytic meshes, no external assets.

Mint uses a hierarchy of rigid pieces. Orbit uses glTF skeletal skinning. Both use
position morph targets. Files are generated at build time outside version control.
"""
import argparse
import json
import zlib
import math
import struct
from collections import defaultdict
from pathlib import Path

pi, cos, sin = math.pi, math.cos, math.sin


def sub(a, b):
    return tuple(x-y for x,y in zip(a,b))


def linear(value):
    value /= 255
    return value/12.92 if value < .04045 else ((value+.055)/1.055)**2.4


class Model:
    def __init__(self, robot):
        self.robot = robot
        self.data = bytearray()
        self.doc = {
            "asset": {"version":"2.0", "generator":"Yuzu original example builder 1.2.0",
                      "copyright":"Yuzu project • OpenAI Codex • CC0-1.0",
                      "extras":{"title":"Orbit" if robot else "Mint","version":"1.2.0",
                                "license":"https://creativecommons.org/publicdomain/zero/1.0/",
                                "source":"https://github.com/wangling-miao/Yuzu/blob/main/tools/make_examples.py"}},
            "scene":0, "scenes":[{"nodes":[0]}], "nodes":[], "meshes":[],
            "materials":[], "bufferViews":[], "accessors":[]}
        self.ids, self.origins, self.colors = {}, {}, {}
        self.geometry = defaultdict(lambda: [[],[]])
        self.targets = {}
        self.closed_surfaces = {}
        self.node("Root",None,(0,0,0))
        self.node("Head","Root",(0,-.69,.02))
        for s, side in [(-1,"Right"),(1,"Left")]:
            self.node(side+"Shoulder","Root",(.34*s,-1.04,0))
            self.node(side+"UpperArm",side+"Shoulder",(.76*s,-1.07,.08))
            self.node(side+"LowerArm",side+"UpperArm",(.83*s,-1.80,.12))
            self.node(side+"Hand",side+"LowerArm",(.86*s,-2.48,.2))
        if robot:
            self.fingers()
        self.bind_count = len(self.ids)

    def fingers(self):
        # Three individually weighted phalanges per digit. Axes are recovered
        # from the rest joints by the same importer used for external models.
        for sign,side in [(-1,"Right"),(1,"Left")]:
            for i,digit in enumerate(("Thumb","Index","Middle","Ring","Little")):
                if i==0:
                    point=(sign*.746,-2.608,.221)
                    angle=-sign*.73
                    lengths=(.106,.084,.070)
                    segments=("Metacarpal","Proximal","Distal")
                    radius=.053
                else:
                    t=i-2.5
                    point=(sign*(.86+.081*t),-2.796+abs(t)*.015,.22)
                    angle=sign*t*.089
                    length=(.282,.304,.278,.22)[i-1]
                    lengths=(length*.435,length*.317,length*.248)
                    segments=("Proximal","Intermediate","Distal")
                    radius=.041-.003*(i==4)
                parent=side+"Hand"
                for j,(suffix,length) in enumerate(zip(segments,lengths)):
                    bone=side+digit+suffix
                    self.node(bone,parent,point)
                    u=(sin(angle),-cos(angle),0)
                    middle=tuple(p+d*length*.50 for p,d in zip(point,u))
                    r=radius*(1-j*.067)
                    color="FFF3D9" if self.robot else "FFE0CD"
                    if self.robot:
                        self.oval(bone,"315471",point,(r*.84,r*.84,r*.84),quality=5)
                    self.oval(bone,color,middle,(r,.50*length+r*(.52 if self.robot else .78),r),
                              angle,quality=6)
                    if j==2:
                        # A dorsal nail / cap makes a roll readable even on a
                        # tiny sprite. It is weighted to this distal joint.
                        self.oval(bone,"F4B279" if self.robot else "F5AC98",
                                  (middle[0],middle[1],middle[2]+r*.95),
                                  (r*.62,length*.36,.006),angle,quality=4)
                    point=tuple(p+d*length for p,d in zip(point,u))
                    parent=bone

    def node(self,name,parent,origin):
        i = self.ids[name] = len(self.doc["nodes"])
        self.origins[name] = origin
        item = {"name":name,"translation":sub(origin,self.origins.get(parent,(0,0,0)))}
        if self.robot and parent:
            item["name"] = name.replace("Left","").replace("Right","").replace("LowerArm","forearm")
            item["name"] += ".L" if name.startswith("Left") else ".R" if name.startswith("Right") else ""
        self.doc["nodes"].append(item)
        if parent:
            self.doc["nodes"][self.ids[parent]].setdefault("children",[]).append(i)

    def patch(self,bone,color,rows,cols,point):
        vertices,indices = self.geometry[bone,color]
        start = len(vertices)
        for j in range(rows+1):
            for k in range(cols):
                vertices.append(point(j/rows,k*math.tau/cols))
        for j in range(rows):
            for k in range(cols):
                a = start+j*cols+k
                b = start+j*cols+(k+1)%cols
                indices.extend([a,b,a+cols,a+cols,b,b+cols])

    def oval(self,bone,color,centre,radii,angle=0,quality=0):
        x,y,z = centre
        w,h,d = radii
        def point(t,a):
            lat = (.5-t)*(pi-.001)
            u,v = w*cos(lat)*cos(a),h*sin(lat)
            return x+u*cos(angle)-v*sin(angle),y+u*sin(angle)+v*cos(angle),z+d*cos(lat)*sin(a)
        n = quality or (16 if max(radii)>.48 else 10 if max(radii)>.1 else 7)
        self.patch(bone,color,n,n*2,point)

    def sweep(self,bone,color,controls,radius,depth=None,start=.7,end=.035):
        def curve(t):
            u = 1-t
            return tuple(sum(q*w for q,w in zip(row,(u**3,3*u*u*t,3*u*t*t,t**3))) for row in zip(*controls))
        def point(t,a):
            x,y,z = curve(t)
            dx,dy,_ = sub(curve(t+.001),curve(t-.001))
            norm = max(.000001,math.hypot(dx,dy))
            shape = (1-t)*start+t*end+(1-(start+end)/2)*sin(t*pi)
            return (x-dy/norm*radius*shape*cos(a),y+dx/norm*radius*shape*cos(a),
                    z+(depth or radius)*shape*sin(a))
        self.patch(bone,color,13,12 if radius>.07 else 7,point)

    def accessor(self,values,dim=3,kind=5126,bounds=False):
        width = {"SCALAR":1,"VEC2":2,"VEC3":3,"VEC4":4,"MAT4":16}
        while len(self.data)%4:
            self.data.append(0)
        start = len(self.data)
        fmt = "<"+str(dim)+{5126:"f",5123:"H",5121:"B",5125:"I"}[kind]
        for row in values:
            self.data.extend(struct.pack(fmt,*((row,) if dim==1 else row)))
        view = {"buffer":0,"byteOffset":start,"byteLength":len(self.data)-start}
        a = {"bufferView":len(self.doc["bufferViews"]),"componentType":kind,"count":len(values),
             "type":next(k for k,v in width.items() if v==dim)}
        if bounds:
            # glTF extrema refer to the stored component precision. Using the
            # intermediate trigonometry here drifted by an ULP between OSes.
            columns = list(zip(*struct.iter_unpack(fmt, self.data[start:])))
            a.update(min=list(map(min,columns)), max=list(map(max,columns)))
        self.doc["bufferViews"].append(view)
        self.doc["accessors"].append(a)
        return len(self.doc["accessors"])-1

    def emissive_panel(self,attrs,vertices,material):
        # Small procedural white swatch. Combining all three color factors on
        # this mesh provides a deterministic test for the generic importer.
        def block(kind,payload):
            return struct.pack(">I",len(payload))+kind+payload+struct.pack(">I",zlib.crc32(kind+payload))
        data=(b"\x89PNG\r\n\x1a\n"+block(b"IHDR",struct.pack(">IIBBBBB",2,2,8,6,0,0,0))+
              block(b"IDAT",zlib.compress((b"\0"+b"\xf0\xff\xff\xff"*2)*2))+block(b"IEND",b""))
        while len(self.data)%4:
            self.data.append(0)
        views=self.doc["bufferViews"]
        self.doc["images"]=[{"bufferView":len(views),"mimeType":"image/png"}]
        views.append({"buffer":0,"byteOffset":len(self.data),"byteLength":len(data)})
        self.data.extend(data)
        self.doc["textures"]=[{"source":0}]
        self.doc["extensionsUsed"]=["KHR_materials_unlit"]
        material["extensions"]={"KHR_materials_unlit":{}}
        material["pbrMetallicRoughness"]["baseColorTexture"]={"index":0}
        material["alphaMode"]="MASK"
        material["alphaCutoff"]=.4
        attrs["COLOR_0"]=self.accessor([(1,.85+.1*y,.96,1) for x,y,z in vertices],4)
        attrs["TEXCOORD_0"]=self.accessor([(.5+.38*x,.5-.38*y) for x,y,z in vertices],2)

    def save(self,path):
        doc = self.doc
        if self.robot:
            matrices = []
            for x,y,z in list(self.origins.values())[:self.bind_count]:
                matrices.append([1,0,0,0,0,1,0,0,0,0,1,0,-x,-y,-z,1])
            doc["skins"]=[{"joints":list(range(self.bind_count)),"inverseBindMatrices":self.accessor(matrices,16)}]
        for bone in dict.fromkeys(b for b,c in self.geometry):
            mesh = {"name":bone+" mesh","primitives":[]}
            targets = self.targets.get(bone,{})
            if targets:
                mesh.update(weights=[0.0]*len(targets),extras={"targetNames":list(targets)})
            for (b,color),(vertices,indices) in self.geometry.items():
                if b!=bone:
                    continue
                if color not in self.colors:
                    self.colors[color]=len(doc["materials"])
                    tint=[linear(x) for x in bytes.fromhex(color)]+[1.0]
                    doc["materials"].append({"name":color,"pbrMetallicRoughness":{
                        "baseColorFactor":tint,"metallicFactor":0,"roughnessFactor":.9}})
                local = vertices if self.robot else [sub(p,self.origins[bone]) for p in vertices]
                attrs = {"POSITION":self.accessor(local,bounds=True)}
                if self.robot:
                    joint = self.ids[bone] if self.ids[bone]<self.bind_count else self.ids["Head"]
                    attrs["JOINTS_0"]=self.accessor([(joint,0,0,0)]*len(local),4,5121)
                    attrs["WEIGHTS_0"]=self.accessor([(1,0,0,0)]*len(local),4)
                prim = {"attributes":attrs, "indices":self.accessor(indices,1,5123),
                        "material":self.colors[color]}
                if self.robot and color=="2A4B61":
                    self.emissive_panel(attrs,vertices,doc["materials"][self.colors[color]])
                if (b,color) in self.closed_surfaces:
                    closed = self.closed_surfaces[b,color]
                    assert len(targets)==1 and len(closed)==len(vertices)
                    offsets = [sub(end,start) for start,end in zip(vertices,closed)]
                    prim["targets"]=[{"POSITION":self.accessor(offsets,bounds=True)}]
                elif targets:
                    prim["targets"]=[{"POSITION":self.accessor([fn(*p) for p in vertices],bounds=True)}
                                     for fn in targets.values()]
                mesh["primitives"].append(prim)
            node=doc["nodes"][self.ids[bone]]
            if self.robot:
                node={"name":bone+" surface","skin":0}
                doc["scenes"][0]["nodes"].append(len(doc["nodes"]))
                doc["nodes"].append(node)
            node["mesh"]=len(doc["meshes"])
            doc["meshes"].append(mesh)
        while len(self.data)%4:
            self.data.append(0)
        doc["buffers"]=[{"byteLength":len(self.data)}]
        text=json.dumps(doc,separators=(",",":")).encode()
        text+=b" "*(-len(text)%4)
        with path.open("wb") as f:
            f.write(struct.pack("<4sIIII",b"glTF",2,len(text)+len(self.data)+28,len(text),0x4E4F534A))
            f.write(text)
            f.write(struct.pack("<I4s",len(self.data),b"BIN\0"))
            f.write(self.data)
        print(path.name,path.stat().st_size,"bytes",len(doc["meshes"]),"meshes")


def draw(robot,path):
    m=Model(robot)
    oval,sweep=m.oval,m.sweep
    ink,peach,cream="432632","FFE0CD","FFF3D9"
    teal,dark,hair,shine="36BEB0","164353","AC422C","F9955D"
    amber="FFB63F"
    h="Head"
    oval("Root",dark,(0,-1.73,-.04),(.926,1.074,.49))
    oval("Root","315471" if robot else teal,(0,-1.70,0),(.9,1.038,.492))
    oval("Root",dark if robot else "D48A64",(0,-.95,.06),(.29,.503,.3))
    oval("Root","FB7650",(0,-1.098,.085),(.868,.226,.533))
    if robot:
        oval(h,dark,(0,.03,-.045),(1.143,1.079,.855))
        oval(h,"F8BA36",(0,.065,.014),(1.118,1.045,.863))
        oval(h,"1B3749",(0,-.059,.318),(.991,.827,.612))
        oval(h,"2A4B61",(0,-.053,.33),(.947,.785,.618))
        oval(h,cream,(-.474,.581,.701),(.179,.029,.03),.444)
        oval(h,dark,(0,1.17,-.061),(.043,.264,.043))
        oval(h,"FF6147",(0,1.376,-.06),(.131,.131,.131))
    else:
        oval(h,ink,(0,.097,-.333),(1.087,1.13,.914))
        oval(h,"702A26",(0,.105,-.299),(1.054,1.117,.92))
        oval(h,"AB5746",(0,-.044,-.019),(.921,.995,.788))
        oval(h,peach,(0,-.019,.017),(.919,.987,.811))
        oval(h,hair,(0,.769,-.03),(.849,.492,.604))
        oval(h,"F7AB93",(0,-.311,.781),(.033,.016,.016))
    for s,side in [(-1,"Right"),(1,"Left")]:
        upper,lower,palm=side+"UpperArm",side+"LowerArm",side+"Hand"
        oval(upper,dark if robot else "247982",(.82*s,-1.44,.059),(.304,.604,.322),-.08*s)
        oval(upper,amber if robot else teal,(.82*s,-1.43,.105),(.287,.583,.317),-.08*s)
        oval(lower,"335672" if robot else "126F7A",(.85*s,-2.04,.148),(.287,.482,.305))
        oval(lower,amber if robot else "2EB4AD",(.85*s,-2.053,.188),(.27,.458,.290))
        oval(lower,cream,(.862*s,-2.317,.199),(.236,.079,.27))
        oval(lower,dark,(.863*s,-2.412,.203),(.209,.104,.214))
        oval(palm,cream if robot else peach,(s*.86,-2.657,.217),(.178,.228,.114))
        if robot:
            oval(palm,dark,(s*.86,-2.661,.115),(.088,.105,.018),quality=6)
            oval(palm,"52E9D7",(s*.86,-2.661,.101),(.057,.067,.011),quality=6)
            oval(palm,"EE8B42",(s*.86,-2.661,.32),(.108,.114,.018),quality=6)
            oval(palm,cream,(s*.86,-2.661,.334),(.042,.073,.008),.45*s,quality=5)
        else:
            sweep(palm,"EB9C80",[(s*.75,-2.659,.127),(s*.81,-2.712,.092),
                  (s*.9,-2.74,.10),(s*.974,-2.713,.128)],.009,.006,.55,.6)
            oval(palm,"FFB99E",(s*.792,-2.616,.114),(.055,.073,.014),-.56*s,quality=6)
        if robot:
            oval(h,cream,(1.067*s,.024,.057),(.173,.387,.285))
            oval(h,"D35337",(1.176*s,.021,.13),(.115,.266,.188))
        else:
            # Copper space buns, cropped bob and asymmetric fringe.
            oval(h,ink,(.946*s,.723,-.193),(.463,.462,.441))
            oval(h,hair,(.947*s,.742,-.164),(.438,.438,.442))
            oval(h,"D85E3D",(.94*s,.829,-.109),(.365,.328,.408))
            oval(h,shine,(.946*s,1.049,.217),(.131,.04,.036),-s*.37)
            oval(h,teal,(.895*s,.494,.141),(.28,.101,.225),-s*.51)
            oval(h,"FFB5A2",(.85*s,-.242,.108),(.149,.184,.173))
            oval(h,amber,(.898*s,-.435,.168),(.068,.098,.079))
            sweep(h,hair,[(.105*s,1.106,.372),(.817*s,1.016,.696),(1.187*s,.283,.317),
                          (.865*s,-.621,.374)],.213,.175)
            sweep(h,"D76136",[(.04*s,1.124,.297),(.764*s,1.087,.67),(.928*s,.547,.667),
                              (.77*s,-.043,.641)],.196,.144)
            sweep(h,shine,[(.49*s,.873,.691),(.592*s,.842,.723),(.713*s,.708,.741),
                           (.766*s,.597,.745)],.036,.021,.2,.21)
            sweep(h,"71342B",[(.182*s,.239,.808),(.322*s,.318,.76),(.477*s,.307,.692),
                 (.55*s,.244,.668)],.025,.023)
            oval(h,"FFB098",(s*.531,-.364,.614),(.153,.05,.028),-s*.08)
            for i in range(-1,2):
                oval(h,"DC755F",(s*.54+i*.048,-.362,.646),(.011,.022,.01),-.55)
        eye="Ocular"+side
        m.node(eye,h,(0,0,0))
        if robot:
            # An LED strip bends slightly as it closes. The specular dot
            # retracts inside the visor, leaving a single luminous arc.
            m.targets[eye]={"blink."+side[0]:
                            lambda x,y,z:(0,-.941*(y+.153)+.020*((abs(x)-.362)/.128)**2,.012)}
            oval(eye,"80FCF0",(s*.362,-.106,.917),(.128,.192,.047))
            oval(eye,cream,(s*.362-.033,-.053,.962),(.055,.066,.018))
            m.closed_surfaces[eye,cream]=[(x,-.153,.74) for x,y,z in m.geometry[eye,cream][0]]
        else:
            # Hide the entire eyeball below the cheek surface at full weight.
            # The lid has its own target with the same topology as the lashes.
            m.targets[eye]={"eyeBlink"+side:lambda x,y,z:(0,-.154-y,.755-.48*x*x-z)}
            oval(eye,"FFFAF4",(s*.36,-.137,.756),(.245,.172,.07))
            oval(eye,"15323F",(s*.346,-.139,.796),(.148,.174,.056))
            oval(eye,"188F8F",(s*.346,-.156,.841),(.121,.141,.031))
            oval(eye,"6AE7C3",(s*.346,-.224,.863),(.102,.066,.018))
            oval(eye,"123849",(s*.346,-.1,.882),(.069,.113,.022))
            oval(eye,"FFFFFF",(s*.346-.058,-.066,.908),(.047,.054,.018))
            oval(eye,"FDFFF3",(s*.346+.062,-.209,.894),(.023,.022,.012))
            sweep(eye,ink,[(.133*s,-.122,.816),(.204*s,.084,.887),(.513*s,.121,.851),(.623*s,-.081,.815)],.035,.026,.19,.64)
            sweep(eye,ink,[(.502*s,-.001,.838),(.572*s,-.03,.838),(.627*s,-.024,.815),(.674*s,.027,.814)],.036,.029,.96,.02)
            sweep(eye,ink,[(.61*s,-.053,.812),(.634*s,-.121,.814),(.59*s,-.184,.818),(.565*s,-.208,.811)],.026,.018,.85,.02)
            closed=eye+"Lid"
            sweep(closed,ink,[(.125*s,-.128,.834),(.24*s,-.194,.831),(.46*s,-.186,.80),
                              (.614*s,-.111,.724)],.023,.018,.20,.62)
            sweep(closed,ink,[(.515*s,-.146,.773),(.56*s,-.153,.755),(.62*s,-.132,.732),
                              (.656*s,-.077,.695)],.021,.018,.90,.05)
            sweep(closed,ink,[(.563*s,-.127,.742),(.59*s,-.134,.738),(.626*s,-.135,.732),
                              (.651*s,-.12,.71)],.014,.012,.83,.03)
            m.closed_surfaces[eye,ink]=m.geometry.pop((closed,ink))[0]
    if not robot:
        sweep(h,"85302A",[(-.113,1.107,.34),(-.726,.942,.784),(-.613,.426,.828),(-.665,.023,.711)],.176,.109)
        sweep(h,hair,[(-.141,1.141,.385),(-.524,.913,.846),(-.492,.535,.861),(-.64,.237,.837)],.209,.129)
        sweep(h,"CC5335",[(-.07,1.129,.341),(.58,1.129,.733),(.532,.529,.751),(.8,.209,.663)],.189,.155)
        sweep(h,hair,[(-.13,1.15,.417),(.385,1.051,.774),(.18,.497,.971),(.57,.354,.817)],.203,.121)
        sweep(h,"82352B",[(-.197,1.092,.421),(-.432,.748,.976),(-.163,.316,.977),(.15,.109,.853)],.184,.145)
        sweep(h,"DB633D",[(-.144,1.137,.455),(-.346,.762,.961),(-.129,.358,.978),(.197,.137,.884)],.188,.146)
        sweep(h,shine,[(-.241,.83,.957),(-.267,.765,1.013),(-.278,.693,1.025),(-.255,.603,1.062)],.05,.024,.28,.3)
        for i in range(2):
            oval(h,"205865",(.654,.545-i*.134,.837),(.212,.054,.034),-.541)
            oval(h,"65E8C9",(.65,.552-i*.134,.854),(.19,.04,.031),-.541)
    lip="Voice"
    m.node(lip,h,(0,0,0))
    m.targets[lip]={
        "aa" if robot else "jawOpen":lambda x,y,z:(0,4.29*(y+.528)-.016,0),
        "happy" if robot else "mouthSmile":lambda x,y,z:(x*.28,.081*(abs(x)/.157)**1.55,0),
        "mouthFunnel":lambda x,y,z:(-.34*x,1.08*(y+.528),.032),
        "mouthPucker":lambda x,y,z:(-.53*x,.18*(y+.528),.067),
        "mouthStretchLeft" if not robot else "mouthStretch.L":lambda x,y,z:(.40*max(x,0),-.13*(y+.528),.005),
        "mouthStretchRight" if not robot else "mouthStretch.R":lambda x,y,z:(.40*min(x,0),-.13*(y+.528),.005),
        "mouthClose":lambda x,y,z:(.06*x,-.67*(y+.528),.005)}
    z=.887 if robot else .754
    oval(lip,"80FCF0" if robot else "793337",(0,-.528,z),(.152,.031,.019))
    oval(lip,"CAFFFF" if robot else "F89491",(0,-.542,z+.016),(.093,.011,.013))
    # The long axis of the tucked blade is local Z. Steering it up must
    # preserve its thickness, even where up cancels the default downward
    # bend. A closed cross section stays visible in a head-on projection.
    m.node("Lingual",h,(0,0,0))
    # The robot has a convex visor. Stow the whole tip inside its shell,
    # including in profile, without reducing its fully extended reach.
    stow=.055 if robot else .020
    hidden=z-.076-stow
    def tip(q):
        return min(1,max(0,(q-hidden+.023)/.046))
    m.targets["Lingual"]={
        "tongueOut":lambda x,y,q:(.91*x,3.40*(y+.533)-.134*tip(q),.153+stow+(.178+.72*stow)*tip(q)),
        "tongueLeft":lambda x,y,q:(.207*tip(q),.082*tip(q),.009*tip(q)),
        "tongueRight":lambda x,y,q:(-.207*tip(q),.082*tip(q),.009*tip(q)),
        "tongueUp":lambda x,y,q:(0,.348*tip(q),.038*tip(q)),
        "tongueDown":lambda x,y,q:(0,-.109*tip(q),.012*tip(q))}
    oval("Lingual","DA415B",(0,-.533,hidden),(.048,.012,.022),quality=10)
    oval("Lingual","FC8190",(0,-.533,hidden+.004),(.042,.010,.022),quality=10)
    oval("Lingual","C14363",(0,-.532,hidden+.026),(.002,.005,.001))
    oval("Lingual","FFD3BB",(-.021,-.536,hidden+.025),(.007,.0016,.002))
    if not robot:
        m.fingers()
    # Scarf and enamel hex badge.
    oval("Root","E24832",(.308,-1.406,.485),(.133,.333,.075),.332)
    oval("Root",amber,(0,-1.178,.609),(.132,.132,.045),quality=5)
    oval("Root",cream,(0,-1.178,.65),(.075,.075,.023),quality=5)
    m.save(path)


if __name__=="__main__":
    cli=argparse.ArgumentParser()
    cli.add_argument("folder",type=Path)
    args=cli.parse_args()
    args.folder.mkdir(parents=True,exist_ok=True)
    draw(False,args.folder/"Mint.glb")
    draw(True,args.folder/"Orbit.glb")

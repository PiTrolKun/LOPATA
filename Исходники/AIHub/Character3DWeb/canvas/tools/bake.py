"""Developer-only CC0 bake. Run with the stand's venv. No image, card or saved character is read."""
from pathlib import Path
import base64, gzip, hashlib, json, os, shutil, sys, tempfile
import numpy as np

OUT = Path(__file__).resolve().parents[1]
ROOT = OUT.parents[3]
BASE = ROOT / 'Тесты/Elfiera_3D_20270101'
FORM = ROOT / 'Тесты/Elfiera_3D_Form_20270101'
SRC = ROOT / '_tmp/Elfiera_3D_Form_20270101'
# Generated in the developer lab from the MPFB body, skeleton and CC0 morph targets.
INPUTS = {
    'posed': '5987AFD93AE59D5C756F537D135C4C4F9B0A63E894843E01B678138664F4E64C',
    'raised': 'A7DCA67E6B9106C341D1C01092DC4A1E08A5F982274C52B9FAFE267026D0A40E',
    'targets': 'ECE151B8DE57292CF7B0A0D4E02B848066DBD0CCFF095BEE21582F8913595952',
    'face_targets': 'BA95C106AF4124B949EA40A29A3E361444AF6F8E0A3277D185F3B37E333F134F'
}
def template(k):
    # Independent, hand-authored radii, front/back depth and arm guides in 1/1000 of height.
    return dict(id=k, radii=[[160,38],[185,77],[218,92],[259,90],[281,88],[315,79],
        [357,71],[390,76],[425,89],[465,102],[503,108],[538,106],[585,102],[649,86],
        [706,73],[757,70],[814,61],[881,47],[927,40],[964,44],[1000,51]],
        depth=[[160,-54,25],[208,-67,44],[242,-84,47],[276,-92,43],[308,-85,41],
        [331,-74,36],[370,-68,34],[410,-74,42],[453,-71,62],[491,-65,73],[529,-68,58],
        [579,-67,41],[640,-62,29],[699,-57,29],[733,-47,27],[792,-34,41],[845,-24,36],
        [915,-25,25],[952,-44,28],[983,-97,28],[1000,-100,24]],
        shoulder=[[155,63],[185,113],[215,133],[267,135],[305,136],[338,138],[392,139],
                  [449,140],[507,150],[554,141]])
def bundle(k,d,meta,fields,keys,cpu_view):
    pieces = {}
    buf = bytearray()
    def put(name,u,kind):
        a = np.ascontiguousarray(u,dtype=kind)
        assert np.isfinite(a).all()
        buf.extend(bytes(-len(buf) % 4))
        pieces[name] = [len(buf), a.size, str(a.dtype)]
        buf.extend(a.tobytes())
    xyz = keys.to_units(d['v'])
    tri, mat = cpu_view.triangles(d)
    # Reverse face orientation after converting the fitting coordinates to Z up.
    n = meta['parts'][0]['n']
    a,b,c = xyz[tri[tri[:,0] < n]].transpose(1,0,2)
    if np.sum(a * np.cross(b,c)) < 0: tri = tri[:,::-1]
    put('base',xyz,'<f4')
    put('tri',tri,'<u4')
    put('material',mat,'u1')
    for slug,a in zip(keys.MORPHS,keys.sculpt(k,d,meta)):
        used = np.nonzero(np.any(a!=0,axis=1))[0]
        put(slug+'At',used,'<u4')
        put(slug+'By',a[used],'<f4')
    body = dict(parts=pieces, n=n, palette=list(meta['palette'].values()),slots=meta['slots'],
                length=len(buf),longHair=len(xyz),ears=[],
                blob=base64.b64encode(gzip.compress(buf,compresslevel=8,mtime=0)).decode())
    fields['actor'] = 'adult'
    (OUT/'adult.json').write_text(json.dumps(dict(body=body,fields=fields),separators=(',',':')),encoding='ascii')

def main(work):
    (work/'build').mkdir()
    for name,pin in INPUTS.items():
        p = SRC/(name+'.npz')
        assert hashlib.sha256(p.read_bytes()).hexdigest().upper() == pin
        shutil.copyfile(p,work/p.name)
    (work/'before.json').write_text(json.dumps([{'path':'posed.npz','sha':INPUTS['posed']}]))
    os.environ.update(ELF_CARD='unused',HUM_CARD='unused',ELF_ROOT=str(BASE),ELF_TMP=str(work),
        BASE_ROOT=str(BASE),BASE_TMP=str(work),FORM_TMP=str(work),FORM_ROOT=str(FORM),FORM_BACKUP=str(work))
    sys.path[:0] = [str(FORM/'src'),str(BASE/'src')]
    import rig_fields, face_fields, template_fit, keys, cpu_view
    geo = rig_fields.geo
    # Keep only the neutral face and a short cap. No portrait likeness or person-specific hair.
    geo.likeness = lambda v: np.zeros_like(v)
    geo.profile = template
    geo.Figure.style = geo.Figure.scalp
    k = 'adult'
    template_fit.LANDMARKS[k] = [1000,986,926,864,794,741,698,648,609,556,533,514,
                                480,448,395,349,322,277,242,212,183,165,148,121,87,56,11]
    geo.produce(k)
    d,meta = cpu_view.data(k)
    np.savez(work/(k+'_saved.npz'),basis=keys.to_units(d['v']).astype('<f4'))
    masks = face_fields.add(k,rig_fields.transfer(k,rig_fields.table()),work,work,rig_fields.subdivide)
    rig_fields.save(k,*masks)
    raw = (work/'build/fields-adult.js').read_text('utf-8')
    bundle(k,d,meta,json.loads(raw.split('window.FORMS.adult=')[1].strip().rstrip(';')),keys,cpu_view)
if __name__ == '__main__':
    with tempfile.TemporaryDirectory() as work: main(Path(work))

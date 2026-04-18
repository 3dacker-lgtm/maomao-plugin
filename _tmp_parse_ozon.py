import re, pathlib
path = pathlib.Path(r"D:\\CodeXDemo\\maomao-plugin-1.1.3\\Ozon Seller API.html")
text = path.read_text(encoding='utf-8', errors='ignore')
start = text.find('id="operation/ProductAPI_ImportProductsV3"')
print('start', start)
if start == -1:
    raise SystemExit(1)
next_op = text.find('id="operation/', start + 10)
if next_op == -1:
    next_op = start + 200000
segment = text[start:next_op]
# locate request schema block
req_idx = segment.find('Request Schema')
resp_idx = segment.find('Response Schema')
if req_idx == -1:
    req_idx = 0
if resp_idx == -1:
    resp_idx = len(segment)
req_segment = segment[req_idx:resp_idx]
rows = re.findall(r'<td[^>]*kind=\"field\"[^>]*title=\"([^\"]+)\"[\s\S]*?</td>\s*<td[^>]*>([\s\S]*?)</td>', req_segment)
fields = []
for name, td in rows:
    mtype = re.search(r'<span class=\"sc-kHOZQx[^\"]*\">([^<]+)</span>', td)
    t = mtype.group(1).strip() if mtype else ''
    desc = re.sub('<[^<]+?>', '', td)
    desc = ' '.join(desc.split())
    fields.append((name, t, desc))
seen = set()
uniq = []
for name,t,desc in fields:
    if name in seen:
        continue
    seen.add(name)
    uniq.append((name,t,desc))
for name,t,desc in uniq:
    print(f"{name}\t{t}\t{desc[:160]}")
print('total', len(uniq))

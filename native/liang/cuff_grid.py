"""Face-aligned cuff grids and transient checks for the 55-branch tree."""

def faces(L,origin,width,delta,outer,edge,inside):
    if not all(type(i) is int and i>=1 for i in (outer,edge,inside)) or inside%2:
        raise ValueError("Expected positive integer counts and an even centre count")
    left=-origin; right=left+width
    if not (width>2*delta>0 and left>=delta-1e-12 and right<=L-delta+1e-12):
        raise ValueError("The vessel must include both cuff transitions")
    nodes=[0.,left-delta,left,left+delta,right-delta,right,right+delta,L]
    ns=[outer,edge,edge,inside,edge,edge,outer]
    if abs(nodes[1])<1e-12:ns[0]=0
    if abs(nodes[-2]-L)<1e-12:ns[-1]=0
    grid=[0.]
    for x,y,k in zip(nodes,nodes[1:],ns):
        if k==0:continue
        if not y>x:raise ValueError("Invalid edge positions")
        grid.extend(x+(y-x)*i/k for i in range(1,k))
        grid.append(y)
    grid[-1]=L
    return grid

def fit(v,edge,outer=8,inside=12,scheme='balanced'):
    x=faces(v['L'],v['cuff_offset_m'],v['cuff_length_m'],v['delta_m'],outer,edge,inside)
    v.update(M=len(x)-1,cuff_faces_m=x,cuff_scheme=scheme)
    if 'contact_face' in v:v['contact_face']=v['M']//2



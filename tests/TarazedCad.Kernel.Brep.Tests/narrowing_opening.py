# Independent check of the narrowing round's volume: the body near one bottom corner of a block whose bottom
# edges are rounded R, "opened" by a ball of radius r (every point that some ball of radius r lying wholly in
# the body covers). Below z = R that is exactly the round of the upright edge carried down the mitre.
import numpy as np, sys
R=float(sys.argv[1]); r=float(sys.argv[2]); N=int(sys.argv[3]); IT=int(sys.argv[4])
rho=R-r
def projC(u,z):
    # onto the quadrant u>=r, z>=r with its corner rounded rho about (R,R)
    pu=np.where(u>=R,u,np.maximum(u,r)); pz=np.where(u>=R,np.maximum(z,r),z)
    both=(u<R)&(z<R)
    du=u-R; dz=z-R; d=np.sqrt(du*du+dz*dz); out=both&(d>rho)
    s=np.where(out,rho/np.maximum(d,1e-300),1.0)
    pu=np.where(both,np.where(out,R+du*s,u),pu); pz=np.where(both,np.where(out,R+dz*s,z),pz)
    return pu,pz
h=R/N; hz=R/N
xs=(np.arange(N)+0.5)*h; zs=(np.arange(N)+0.5)*hz
total=0.0
X,Y=np.meshgrid(xs,xs,indexing='ij')
for z0 in zs:
    Z=np.full_like(X,z0)
    inB=np.ones_like(X,bool)
    if z0<R:
        inB&=~((Y<R)&((Y-R)**2+(z0-R)**2>R*R)); inB&=~((X<R)&((X-R)**2+(z0-R)**2>R*R))
    x=X.copy(); y=Y.copy(); z=Z.copy()
    p1=np.zeros((3,)+X.shape); p2=np.zeros((3,)+X.shape)
    for it in range(IT):
        ax,ay,az=x+p1[0],y+p1[1],z+p1[2]
        ny,nz=projC(ay,az); nx=ax
        p1[0]=ax-nx; p1[1]=ay-ny; p1[2]=az-nz
        bx,by,bz=nx+p2[0],ny+p2[1],nz+p2[2]
        mx,mz=projC(bx,bz); my=by
        p2[0]=bx-mx; p2[1]=by-my; p2[2]=bz-mz
        x,y,z=mx,my,mz
    d=np.sqrt((x-X)**2+(y-Y)**2+(z-Z)**2)
    total+=np.count_nonzero(inB&(d>r))*h*h*hz
print(f"R={R} r={r} N={N} it={IT} removed below z=R: {total:.6f}")

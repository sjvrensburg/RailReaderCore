# Draws page.gray.gz (618x800, 8-bit grey), the page int8-check looks at: our own text, so there is
# nothing to license. Needs matplotlib and pillow. Usage: python gen_page.py page.gray.gz
import sys, gzip
import matplotlib; matplotlib.use("Agg")
matplotlib.rcParams["mathtext.fontset"]="cm"; matplotlib.rcParams["font.family"]="DejaVu Serif"
import matplotlib.pyplot as plt, numpy as np, textwrap
from PIL import Image
f=plt.figure(figsize=(8.5,11),dpi=200); y=[.93]
def t(s,size=10,x=.12,ha="left",dy=.019,**k): f.text(x,y[0],s,fontsize=size,ha=ha,va="top",**k); y[0]-=dy
def para(s):
    for l in textwrap.wrap(s,88): t(l,9.5,dy=.0165)
    y[0]-=.012
def eq(s,n): f.text(.5,y[0]-.004,s,fontsize=13,ha="center",va="top"); f.text(.88,y[0]-.01,f"({n})",fontsize=10,ha="right",va="top"); y[0]-=.062
t("Damped Oscillators: A Short Note",18,.5,"center",.035); t("RailReaderCore test page",11,.5,"center",.04)
t("1  Introduction",13,weight="bold",dy=.028)
para("A mass on a spring that loses energy to friction returns to rest. How it does so depends on the ratio of the friction to the stiffness of the spring. This note collects the equations of the motion and draws the solution for one choice of the constants.")
para("We write m for the mass, c for the friction coefficient and k for the stiffness. The position of the mass at time t is x, measured from the point of rest.")
t("2  Equations of motion",13,weight="bold",dy=.028)
para("Newton's second law gives a linear equation of the second order for the position:")
eq(r"$m\,\frac{d^2x}{dt^2} + c\,\frac{dx}{dt} + kx = 0$",1)
para("When the friction is small the solution is a cosine inside a decaying envelope, with an amplitude and a phase that the initial position and velocity determine:")
eq(r"$x(t) = A\,e^{-\gamma t}\,\cos(\omega t + \varphi), \qquad \omega = \sqrt{\frac{k}{m} - \gamma^2}$",2)
para("The energy that has been lost up to time T is the integral of the power of the friction force, which is never negative:")
eq(r"$E(T) = \int_0^T c\,\left(\frac{dx}{dt}\right)^2 dt \;=\; \sum_{n=1}^{N} \Delta E_n$",3)
t("3  Example",13,weight="bold",dy=.028)
para("Figure 1 shows the position for a decay rate of 0.3 and an angular frequency of 4. The envelope is drawn with dashed lines.")
a=f.add_axes([.27,y[0]-.17,.46,.165]); s=np.linspace(0,10,600); a.plot(s,np.exp(-.3*s)*np.cos(4*s),"k",lw=1); a.plot(s,np.exp(-.3*s),"k--",s,-np.exp(-.3*s),"k--",lw=.7); a.tick_params(labelsize=7); a.set_xlabel("time",fontsize=8); a.set_ylabel("position",fontsize=8)
y[0]-=.212; t("Figure 1: Position of the damped oscillator against time, with its envelope.",9,.5,"center")
f.text(.5,.04,"1",fontsize=9,ha="center")
f.canvas.draw(); im=Image.fromarray(np.asarray(f.canvas.buffer_rgba())[...,:3]).convert("L")
im=im.resize((618,800),Image.LANCZOS); open(sys.argv[1], "wb").write(gzip.compress(im.tobytes(), 9, mtime=0))

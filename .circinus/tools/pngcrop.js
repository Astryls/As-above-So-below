// node pngcrop.js in.png out.png x y w h scale
const fs=require('fs'),zlib=require('zlib');
const [,,inp,out,X,Y,W,H,S]=process.argv;const x0=+X,y0=+Y,w=+W,h=+H,s=+(S||1);
const buf=fs.readFileSync(inp);let p=8,width,height,ct,bd,idat=[];
while(p<buf.length){const len=buf.readUInt32BE(p),type=buf.toString('ascii',p+4,p+8),d=buf.slice(p+8,p+8+len);
if(type==='IHDR'){width=d.readUInt32BE(0);height=d.readUInt32BE(4);bd=d[8];ct=d[9];}
if(type==='IDAT')idat.push(d);p+=12+len;}
const bpp={2:3,6:4}[ct];if(bd!==8||!bpp)throw 'unsupported '+ct+' '+bd;
const raw=zlib.inflateSync(Buffer.concat(idat));const stride=width*bpp;const px=Buffer.alloc(height*stride);
let prev=Buffer.alloc(stride);
for(let yy=0;yy<height;yy++){const f=raw[yy*(stride+1)];const line=raw.slice(yy*(stride+1)+1,(yy+1)*(stride+1));const cur=Buffer.alloc(stride);
for(let i=0;i<stride;i++){const a=i>=bpp?cur[i-bpp]:0,b=prev[i],c=i>=bpp?prev[i-bpp]:0;let v=line[i];
if(f===1)v+=a;else if(f===2)v+=b;else if(f===3)v+=(a+b)>>1;else if(f===4){const pp=a+b-c,pa=Math.abs(pp-a),pb=Math.abs(pp-b),pc=Math.abs(pp-c);v+=(pa<=pb&&pa<=pc)?a:(pb<=pc?b:c);}
cur[i]=v&255;}cur.copy(px,yy*stride);prev=cur;}
const ow=w*s,oh=h*s;const o=Buffer.alloc(oh*(ow*3+1));
for(let yy=0;yy<oh;yy++){o[yy*(ow*3+1)]=0;for(let xx=0;xx<ow;xx++){const sx=x0+Math.floor(xx/s),sy=y0+Math.floor(yy/s);const si=sy*stride+sx*bpp,di=yy*(ow*3+1)+1+xx*3;o[di]=px[si];o[di+1]=px[si+1];o[di+2]=px[si+2];}}
function chunk(t,d){const l=Buffer.alloc(4);l.writeUInt32BE(d.length);const td=Buffer.concat([Buffer.from(t),d]);const c=Buffer.alloc(4);c.writeUInt32BE(crc(td)>>>0);return Buffer.concat([l,td,c]);}
function crc(b){let c,cr=0xffffffff;for(let n=0;n<b.length;n++){c=(cr^b[n])&255;for(let k=0;k<8;k++)c=c&1?0xedb88320^(c>>>1):c>>>1;cr=(cr>>>8)^c;}return cr^0xffffffff;}
const ih=Buffer.alloc(13);ih.writeUInt32BE(ow,0);ih.writeUInt32BE(oh,4);ih[8]=8;ih[9]=2;
fs.writeFileSync(out,Buffer.concat([Buffer.from([137,80,78,71,13,10,26,10]),chunk('IHDR',ih),chunk('IDAT',zlib.deflateSync(o)),chunk('IEND',Buffer.alloc(0))]));
console.log('ok',width,height,'->',ow,oh);

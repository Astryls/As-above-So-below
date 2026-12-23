// node pngsample.js in.png x y w h  -> mean RGB of the region
const fs=require('fs'),zlib=require('zlib');const [,,inp,X,Y,W,H]=process.argv;
const buf=fs.readFileSync(inp);let p=8,width,height,ct,idat=[];
while(p<buf.length){const len=buf.readUInt32BE(p),type=buf.toString('ascii',p+4,p+8),d=buf.slice(p+8,p+8+len);if(type==='IHDR'){width=d.readUInt32BE(0);height=d.readUInt32BE(4);ct=d[9];}if(type==='IDAT')idat.push(d);p+=12+len;}
const bpp={2:3,6:4}[ct];const raw=zlib.inflateSync(Buffer.concat(idat));const stride=width*bpp;const px=Buffer.alloc(height*stride);let prev=Buffer.alloc(stride);
for(let yy=0;yy<height;yy++){const f=raw[yy*(stride+1)];const line=raw.slice(yy*(stride+1)+1,(yy+1)*(stride+1));const cur=Buffer.alloc(stride);for(let i=0;i<stride;i++){const a=i>=bpp?cur[i-bpp]:0,b=prev[i],c=i>=bpp?prev[i-bpp]:0;let v=line[i];if(f===1)v+=a;else if(f===2)v+=b;else if(f===3)v+=(a+b)>>1;else if(f===4){const pp=a+b-c,pa=Math.abs(pp-a),pb=Math.abs(pp-b),pc=Math.abs(pp-c);v+=(pa<=pb&&pa<=pc)?a:(pb<=pc?b:c);}cur[i]=v&255;}cur.copy(px,yy*stride);prev=cur;}
let r=0,g=0,b=0,n=0;for(let y=+Y;y<+Y+ +H;y++)for(let x=+X;x<+X+ +W;x++){const i=y*stride+x*bpp;r+=px[i];g+=px[i+1];b+=px[i+2];n++;}
console.log(Math.round(r/n),Math.round(g/n),Math.round(b/n));

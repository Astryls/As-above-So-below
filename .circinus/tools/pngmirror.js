// node pngmirror.js in.png out.png  -> 2x2 mirror tile (seamless when repeated)
const fs=require('fs'),zlib=require('zlib');const [,,inp,out]=process.argv;
const buf=fs.readFileSync(inp);let p=8,w,h,ct,idat=[];
while(p<buf.length){const len=buf.readUInt32BE(p),type=buf.toString('ascii',p+4,p+8),d=buf.slice(p+8,p+8+len);if(type==='IHDR'){w=d.readUInt32BE(0);h=d.readUInt32BE(4);ct=d[9];}if(type==='IDAT')idat.push(d);p+=12+len;}
const bpp={2:3,6:4}[ct];const raw=zlib.inflateSync(Buffer.concat(idat));const stride=w*bpp;const px=Buffer.alloc(h*stride);let prev=Buffer.alloc(stride);
for(let y=0;y<h;y++){const f=raw[y*(stride+1)];const line=raw.slice(y*(stride+1)+1,(y+1)*(stride+1));const cur=Buffer.alloc(stride);for(let i=0;i<stride;i++){const a=i>=bpp?cur[i-bpp]:0,b=prev[i],c=i>=bpp?prev[i-bpp]:0;let v=line[i];if(f===1)v+=a;else if(f===2)v+=b;else if(f===3)v+=(a+b)>>1;else if(f===4){const pp=a+b-c,pa=Math.abs(pp-a),pb=Math.abs(pp-b),pc=Math.abs(pp-c);v+=(pa<=pb&&pa<=pc)?a:(pb<=pc?b:c);}cur[i]=v&255;}cur.copy(px,y*stride);prev=cur;}
const W=w*2,H=h*2,o=Buffer.alloc(H*(W*3+1));
for(let y=0;y<H;y++){for(let x=0;x<W;x++){const sx=x<w?x:W-1-x,sy=y<h?y:H-1-y;const si=sy*stride+sx*bpp,di=y*(W*3+1)+1+x*3;o[di]=px[si];o[di+1]=px[si+1];o[di+2]=px[si+2];}}
function crc(b){let c,cr=0xffffffff;for(let n=0;n<b.length;n++){c=(cr^b[n])&255;for(let k=0;k<8;k++)c=c&1?0xedb88320^(c>>>1):c>>>1;cr=(cr>>>8)^c;}return cr^0xffffffff;}
function chunk(t,d){const l=Buffer.alloc(4);l.writeUInt32BE(d.length);const td=Buffer.concat([Buffer.from(t),d]);const c=Buffer.alloc(4);c.writeUInt32BE(crc(td)>>>0);return Buffer.concat([l,td,c]);}
const ih=Buffer.alloc(13);ih.writeUInt32BE(W,0);ih.writeUInt32BE(H,4);ih[8]=8;ih[9]=2;
fs.writeFileSync(out,Buffer.concat([Buffer.from([137,80,78,71,13,10,26,10]),chunk('IHDR',ih),chunk('IDAT',zlib.deflateSync(o)),chunk('IEND',Buffer.alloc(0))]));console.log('ok',W,H);

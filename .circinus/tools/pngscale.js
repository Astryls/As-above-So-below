// node pngscale.js in.png out.png factor   -> box-downscale by an integer factor, RGBA out; prints mean RGB of opaque pixels
const fs=require("fs"),zlib=require("zlib");const [,,inp,out,F,TR,TG,TB]=process.argv;const f=+F;const tint=[TR,TG,TB].map(v=>v===undefined?1:+v);
const buf=fs.readFileSync(inp);let p=8,w,h,ct,idat=[];
while(p<buf.length){const len=buf.readUInt32BE(p),type=buf.toString('ascii',p+4,p+8),d=buf.slice(p+8,p+8+len);if(type==='IHDR'){w=d.readUInt32BE(0);h=d.readUInt32BE(4);ct=d[9];if(d[8]!==8||d[12])throw 'unsupported';}if(type==='IDAT')idat.push(d);p+=12+len;}
const bpp={2:3,6:4}[ct];if(!bpp)throw 'ct '+ct;const raw=zlib.inflateSync(Buffer.concat(idat));const stride=w*bpp;const px=Buffer.alloc(h*stride);let prev=Buffer.alloc(stride);
for(let y=0;y<h;y++){const ft=raw[y*(stride+1)];const line=raw.subarray(y*(stride+1)+1,(y+1)*(stride+1));const cur=Buffer.alloc(stride);for(let i=0;i<stride;i++){const a=i>=bpp?cur[i-bpp]:0,b=prev[i],c=i>=bpp?prev[i-bpp]:0;let v=line[i];if(ft===1)v+=a;else if(ft===2)v+=b;else if(ft===3)v+=(a+b)>>1;else if(ft===4){const pp=a+b-c,pa=Math.abs(pp-a),pb=Math.abs(pp-b),pc=Math.abs(pp-c);v+=(pa<=pb&&pa<=pc)?a:(pb<=pc?b:c);}cur[i]=v&255;}cur.copy(px,y*stride);prev=cur;}
const W=Math.floor(w/f),H=Math.floor(h/f),o=Buffer.alloc(H*(W*4+1));let mr=0,mg=0,mb=0,mn=0;
for(let y=0;y<H;y++)for(let x=0;x<W;x++){let r=0,g=0,b=0,a=0;for(let yy=0;yy<f;yy++)for(let xx=0;xx<f;xx++){const i=(y*f+yy)*stride+(x*f+xx)*bpp;const al=bpp===4?px[i+3]:255;r+=px[i]*al;g+=px[i+1]*al;b+=px[i+2]*al;a+=al;}
const di=y*(W*4+1)+1+x*4;const n=f*f;if(a>0){o[di]=Math.round(r/a*tint[0]);o[di+1]=Math.round(g/a*tint[1]);o[di+2]=Math.round(b/a*tint[2]);}o[di+3]=Math.round(a/n);if(a/n>200){mr+=o[di];mg+=o[di+1];mb+=o[di+2];mn++;}}
function crc(b){let c,cr=0xffffffff;for(let n=0;n<b.length;n++){c=(cr^b[n])&255;for(let k=0;k<8;k++)c=c&1?0xedb88320^(c>>>1):c>>>1;cr=(cr>>>8)^c;}return cr^0xffffffff;}
function chunk(t,d){const l=Buffer.alloc(4);l.writeUInt32BE(d.length);const td=Buffer.concat([Buffer.from(t),d]);const c=Buffer.alloc(4);c.writeUInt32BE(crc(td)>>>0);return Buffer.concat([l,td,c]);}
const ih=Buffer.alloc(13);ih.writeUInt32BE(W,0);ih.writeUInt32BE(H,4);ih[8]=8;ih[9]=6;
fs.writeFileSync(out,Buffer.concat([Buffer.from([137,80,78,71,13,10,26,10]),chunk('IHDR',ih),chunk('IDAT',zlib.deflateSync(o,{level:9})),chunk('IEND',Buffer.alloc(0))]));
console.log(out,W,H,'mean',mn?[mr/mn,mg/mn,mb/mn].map(Math.round).join(','):'-');

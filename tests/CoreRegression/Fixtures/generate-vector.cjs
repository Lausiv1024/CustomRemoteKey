const crypto = require('node:crypto');
const key = Buffer.from(Array.from({length:32}, (_,i)=>i));
const nonce = Buffer.alloc(12); nonce.write('CTRL'); nonce.writeBigUInt64BE(1n,4);
const cipher = crypto.createCipheriv('aes-256-gcm', key, nonce);
const encrypted = Buffer.concat([cipher.update(Buffer.from([1,0,0,1])), cipher.final()]);
const counter=Buffer.alloc(8); counter.writeBigUInt64BE(1n);
console.log(Buffer.concat([counter,encrypted,cipher.getAuthTag()]).toString('hex').toUpperCase());

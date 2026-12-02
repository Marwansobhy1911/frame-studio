"use strict";

// This function runs in the photo-analysis worker, using the bundled YOLOX Nano
// ONNX model. The only retained detections are people and presentation screens.
function createSubjectDetector(assets) {
  const side = 416, plane = side * side;
  let session;

  async function unpack(base64) {
    const bytes = Uint8Array.from(atob(base64), value => value.charCodeAt(0));
    return new Response(new Blob([bytes]).stream().pipeThrough(new DecompressionStream("gzip"))).arrayBuffer();
  }

  async function initialize() {
    const [wasm, model] = await Promise.all([unpack(assets.wasm), unpack(assets.model)]);
    assets=null;
    ort.env.wasm.numThreads = 1;
    const url=URL.createObjectURL(new Blob([wasm],{type:"application/wasm"}));
    ort.env.wasm.wasmPaths={"ort-wasm-simd.wasm":url};
    try{return await ort.InferenceSession.create(model,{executionProviders:["wasm"]});}
    finally{URL.revokeObjectURL(url);}
  }

  function overlap(a,b) {
    const w = Math.max(0, Math.min(a.right,b.right) - Math.max(a.left,b.left));
    const h = Math.max(0, Math.min(a.bottom,b.bottom) - Math.max(a.top,b.top));
    const intersection = w*h;
    return intersection / ((a.right-a.left)*(a.bottom-a.top)+(b.right-b.left)*(b.bottom-b.top)-intersection);
  }

  function suppress(detections) {
    const kept = [];
    for (const box of detections.sort((a,b) => b.score-a.score)) {
      if (!kept.some(other => other.kind===box.kind && overlap(box,other)>.48)) kept.push(box);
    }
    return kept;
  }

  async function scan(model,image,left,top,width,height,tile) {
    const scale = side / Math.max(width,height);
    const canvas = new OffscreenCanvas(side,side);
    const ctx = canvas.getContext("2d",{willReadFrequently:true});
    ctx.fillStyle = "rgb(114,114,114)";
    ctx.fillRect(0,0,side,side);
    ctx.drawImage(image,left,top,width,height,0,0,width*scale,height*scale);
    const rgba = ctx.getImageData(0,0,side,side).data;
    const values = new Float32Array(3*plane);
    for (let i=0;i<plane;i++) {
      values[i]=rgba[i*4+2]; values[i+plane]=rgba[i*4+1]; values[i+2*plane]=rgba[i*4];
    }
    const input = new ort.Tensor("float32", values, [1,3,side,side]);
    const outputs = await model.run({[model.inputNames[0]]:input});
    const predicted = outputs[model.outputNames[0]].data;
    const boxes = [];
    let anchor = 0;
    for (const stride of [8,16,32]) {
      const count = side/stride;
      for (let row=0;row<count;row++) for (let col=0;col<count;col++,anchor++) {
        const i=anchor*85, objectness=predicted[i+4];
        const person=objectness*predicted[i+5];
        const screen=objectness*predicted[i+67]; // COCO class 62: television / monitor.
        if (person<.23 && screen<.18) continue;
        const kind=person>=.23 && (screen<.18 || person>=screen)?"person":"screen";
        const x=(predicted[i]+col)*stride, y=(predicted[i+1]+row)*stride;
        const halfW=Math.exp(predicted[i+2])*stride/2, halfH=Math.exp(predicted[i+3])*stride/2;
        if (x>=width*scale || y>=height*scale) continue;
        const x0=x-halfW,x1=x+halfW,y0=y-halfH,y1=y+halfH;
        if (tile && ((left>0 && x0<3) || (left+width<image.width && x1>width*scale-3))) continue;
        const box={
          kind,score:kind==="person"?person:screen,
          left:Math.max(0,(left+x0/scale)/image.width),
          top:Math.max(0,(top+y0/scale)/image.height),
          right:Math.min(1,(left+x1/scale)/image.width),
          bottom:Math.min(1,(top+y1/scale)/image.height)
        };
        if(box.right>box.left && box.bottom>box.top)boxes.push(box);
      }
    }
    return suppress(boxes);
  }

  return async (image,faces) => {
    session ||= initialize();
    const model = await session;
    const {width,height}=image;
    const boxes = await scan(model,image,0,0,width,height,false);
    const people=boxes.filter(box=>box.kind==="person").length;
    // Inspect overlapping regions on crowded or distant landscape photos.
    if(width/height>1.3 && (faces.length>=8 || people<3)){
      const region=Math.ceil(width*.63);
      boxes.push(...await scan(model,image,0,0,region,height,true));
      boxes.push(...await scan(model,image,width-region,0,region,height,true));
    }
    return suppress(boxes);
  };
}

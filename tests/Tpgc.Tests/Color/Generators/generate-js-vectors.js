'use strict';
// Generates C# test vectors by running the specification's JavaScript.
const fs=require('fs'),path=require('path'),vm=require('vm');
const root=process.argv[2];
const cm=require(path.join(root,'usr/share/PGenerator/webui-colour-math.js'));
const appSrc=fs.readFileSync(path.join(root,'usr/share/PGenerator/webui-app.js'),'utf8').split(/\r?\n/);
function extract(name){
 const start=appSrc.findIndex(l=>l.startsWith('function '+name+'('));
 if(start<0) throw new Error('missing '+name);
 let end=start;
 // single-line function
 const open=(appSrc[start].match(/\{/g)||[]).length,close=(appSrc[start].match(/\}/g)||[]).length;
 if(open>0&&open===close) return appSrc[start];
 while(appSrc[end]!=='}') end++;
 return appSrc.slice(start,end+1).join('\n');
}
const names=['hlgOotf','hlgOetf','hlgInverseOetf','hlgBlackLift','hlgEotf','hlgInverseEotfSignal','hlgRgbEotf','hlgRgbInverseEotfSignal',
 'bt2390Tonemap','cieLstar','deltaEuv','deltaELuv','lstar','_hcfrUV','deltaELuvHCFR','deltaE76Lab','deltaE94','deltaECMC','ynToLstar',
 'xyzToLinRgb','rgbBalanceLstar','rgbBalanceHCFR','meterColorPatchRgbBalance','meterPerceptualRgbBalanceGain',
 'meterDvAbsoluteChartTargetLuminance','meterDvRelativeChartTargetLuminance'];
const G={
 bt709:{white:{x:0.3127,y:0.3290},xyzToRgb:[[3.2404548360,-1.5371388501,-0.4985315469],[-0.9692663899,1.8760109288,0.0415560823],[0.0556434196,-0.2040258543,1.0572251625]]},
 bt2020:{white:{x:0.3127,y:0.3290},xyzToRgb:[[1.7166511880,-0.3556707838,-0.2533662814],[-0.6666843518,1.6164812366,0.0157685458],[0.0176398574,-0.0427706133,0.9421031212]]},
 p3dci:{white:{x:0.3140,y:0.3510},xyzToRgb:[[2.7253940305,-1.0180030062,-0.4401631952],[-0.7951680258,1.6897320548,0.0226471906],[0.0412418914,-0.0876390192,1.1009293786]]}
};
const S={gamut:'bt709',mode:'absolute',tgtLum:0,peak:100,target:null};
const ctx=Object.assign({},cm,{
 Math,Number,console,S,
 meterChartPqEncodeNormalized:cm.meterChartPqEncodeNormalized,
 meterTargetWhitePoint:()=>{const w=G[S.gamut].white;const u=cm.xyToUnitXyz(w.x,w.y);return {x:w.x,y:w.y,X:u.X,Y:1,Z:u.Z};},
 meterAnalysisGamut:()=>G[S.gamut],
 meterReadingXYZ:r=>r?{X:r.X,Y:r.Y,Z:r.Z}:null,
 meterResolveGreyRefMode:m=>m,
 meterGreyscaleTargetSlotIre:r=>r.ire,
 meterGreyTargetPeak:()=>S.peak,
 meterBlackReadingY:()=>0,
 meterGreyYnReferenceWhiteY:(w,y)=>y,
 meterChartIsHdr:()=>false,meterChartIsDv:()=>false,
 meterReadingIsPeakHeadroom:()=>false,
 meterHistoryWorkerTargetY:()=>null,
 meterGreyTargetLuminanceForChartPoint:()=>S.tgtLum,
 meterBalanceTargetRow:()=>({}),
 meterColorDeltaTargetXYZ:()=>S.target,
 meterDvTargetSignalFraction:(ire)=>cm.clampNum(ire/100,0,1),
 meterDvAbsoluteTargetRollOffFraction:(p)=>cm.meterChartPqEncodeNormalized(p>0?p:1000)
});
vm.createContext(ctx);
vm.runInContext(names.map(extract).join('\n'),ctx);
const J=n=>vm.runInContext(n,ctx);

const out=[];
const num=v=>{
 if(v===null||v===undefined||Number.isNaN(v)) return 'double.NaN';
 if(v===Infinity) return 'double.PositiveInfinity';
 if(v===-Infinity) return 'double.NegativeInfinity';
 let s=String(v); if(!/[.eE]/.test(s)) s+='.0'; return s;
};
function table(name,rows){
 out.push(' public static readonly double[][] '+name+' =\n [\n'+rows.map(r=>'  ['+r.map(num).join(', ')+'],').join('\n')+'\n ];\n');
}
// deterministic pseudo-random numbers
let seed=12345;
const rnd=()=>{seed=(seed*1103515245+12345)%2147483648;return seed/2147483648;};
const range=(a,b)=>a+(b-a)*rnd();

table('PqEncode',[-1,0,1e-4,0.005,0.1,1,10,100,203,1000,4000,10000,20000].map(n=>[n,cm.pqEncodeNormalized(n)]));
table('PqDecodeNits',[-0.1,0,0.001,0.01,0.1,0.25,0.5,0.5081,0.75,0.9,1,1.2].map(s=>[s,cm.meterChartPqDecodeNormalized(s)]));
table('SrgbDecode',[-0.2,0,0.02,0.04045,0.0405,0.2,0.5,0.8,1,1.3].map(s=>[s,cm.srgbDecodeUnbounded(s),cm.srgbDecodeBounded(s)]));
table('SrgbEncode',[-0.2,0,0.001,0.0031308,0.004,0.2,0.5,0.8,1,1.3].map(s=>[s,cm.srgbEncodeUnbounded(s),cm.srgbEncodeBounded(s)]));
{
 const rows=[];
 for(const [lw,lb] of [[100,0],[100,0.05],[120,0.3],[250,1],[0,0],[100,150],[80,-1],[-5,0.1]])
  for(const v of [-0.1,0,0.02,0.1,0.25,0.5,0.75,1,1.09]) rows.push([v,lw,lb,cm.bt1886Eotf(v,lw,lb),cm.bt1886Luminance1dAb(v,lw,lb),cm.bt1886RelativeLuminance3dRootBlend(v,lw,lb)]);
 table('Bt1886',rows);
}
{
 const rows=[];
 for(const [p,lb] of [[100,0],[100,0.5],[250,0.02],[0,0.1]])
  for(const v of [-0.1,0,0.03,0.1,0.5,1,1.2]) rows.push([v,p,lb,cm.meterPowerTargetLuminance(v,p,2.2,lb),cm.meterPowerTargetLuminance(v,p,2.4,lb),cm.meterSrgbTargetLuminance(v,p,lb)]);
 table('ChartPowerTargets',rows);
}
table('HlgGamma',[0,100,300,400,600,1000,1500,2000,2500,4000].map(p=>[p,J('hlgOotf')(p)]));
table('HlgOetf',[-0.1,0,0.001,1/12,0.084,0.2,0.5,1,1.2].map(x=>[x,J('hlgOetf')(x),J('hlgInverseOetf')(x)]));
{
 const rows=[];
 for(const [mn,mx] of [[0,1000],[0.005,1000],[0.1,600],[0,4000],[0.05,300],[0,0]])
  for(const v of [0,0.05,0.25,0.5,0.75,1]){
   const L=J('hlgEotf')(v,mn,mx);
   rows.push([v,mn,mx,L,J('hlgInverseEotfSignal')(L,mn,mx)]);
  }
 table('HlgEotf',rows);
}
{
 const rows=[];
 for(const [mn,mx] of [[0,1000],[0.005,1000],[0.1,600],[0,4000]])
  for(let i=0;i<6;i++){
   const rgb=i===0?[0,0,0]:i===1?[1,0,0]:i===2?[0.5,0.5,0.5]:[rnd(),rnd(),rnd()];
   const d=J('hlgRgbEotf')(rgb,mn,mx);
   const inv=J('hlgRgbInverseEotfSignal')(d,mn,mx);
   rows.push([...rgb,mn,mx,...d,...inv]);
  }
 table('HlgRgb',rows);
}
table('Bt2390',[[0,1000,600],[50,1000,600],[300,1000,600],[500,1000,600],[900,1000,600],[1000,1000,600],[2000,4000,800],[4000,4000,800],[100,4000,800],[500,600,1000],[700,600,1000],[5,0,100]].map(r=>[...r,J('bt2390Tonemap')(...r)]));
{
 const rows=[];
 const W=[0.95047,1,1.08883];
 const xs=[[0.2,0.3,0.4],[0.001,0.002,0.001],[0,0,0],[-0.01,0.005,-0.02],[0.95047,1,1.08883],[0.5,0.2,0.05],[1.2,1.1,0.9]];
 for(const x of xs){
  const a=cm.xyzToLabWithWhite(...x,...W,'signed_linear'),b=cm.xyzToLabWithWhite(...x,...W,'ratio_floor_1e_minus_9');
  rows.push([...x,...W,a.L,a.a,a.b,b.L,b.a,b.b]);
 }
 const W2=[96.4,100,82.5];
 for(let i=0;i<5;i++){const x=[range(0,96),range(0,100),range(0,82)];const a=cm.xyzToLabWithWhite(...x,...W2,'signed_linear'),b=cm.xyzToLabWithWhite(...x,...W2,'ratio_floor_1e_minus_9');rows.push([...x,...W2,a.L,a.a,a.b,b.L,b.a,b.b]);}
 table('Lab',rows);
}
{
 const rows=[];
 const pairs=[[[50,0,0],[50,0,0]],[[50,0,0],[60,0,0]],[[0,0,0],[100,0,0]],[[50,2.5,0],[50,0,-2.5]],[[50,-1,2],[50,0,0]],[[20,30,-40],[22,-30,40]],[[60,0.0001,0],[60,-0.0001,0]]];
 for(let i=0;i<40;i++) pairs.push([[range(0,100),range(-100,100),range(-100,100)],[range(0,100),range(-100,100),range(-100,100)]]);
 for(let i=0;i<15;i++){const a=[range(0,100),range(-60,60),range(-60,60)];pairs.push([a,[a[0]+range(-2,2),a[1]+range(-2,2),a[2]+range(-2,2)]]);}
 for(const [p,q] of pairs){
  const a={L:p[0],a:p[1],b:p[2]},b={L:q[0],a:q[1],b:q[2]};
  const ym=range(0,200),yr=range(0,200);
  rows.push([...p,...q,cm.deltaE2000(a,b),J('deltaE76Lab')(a,b),J('deltaE94')(a,b,1,1,1),J('deltaE94')(a,b,2,1,1.5),J('deltaECMC')(a,b,1,1),J('deltaECMC')(a,b,2,1),ym,yr,cm.deltaE2000JND(a,b,ym,yr),cm.deltaE2000JND(a,b,0,0)]);
 }
 table('LabDifferences',rows);
}
table('LightnessThreshold',[0,0.001,0.005,0.05,0.5,0.8856,1,10,100,1000,10000].map(l=>[l,cm.bartenJND(l)]));
{
 const rows=[];
 const xyzs=[[0,0,0],[95.047,100,108.883],[0.01,0.01,0.01],[41.24,21.26,1.93],[35.76,71.52,11.92],[18.05,7.22,95.05],[950,1000,1089],[9504,10000,10890],[20000,20000,20000],[-1,2,3],[5,0.1,0.2]];
 for(let i=0;i<25;i++) xyzs.push([range(0,1200),range(0,1200),range(0,1200)]);
 for(let i=0;i<xyzs.length;i++){
  const a=xyzs[i],b=xyzs[(i*7+3)%xyzs.length];
  const c=a.map(v=>v*range(0.97,1.03));
  const it=cm.xyzToICtCp(...a);
  rows.push([...a,...b,...c,it.I,it.T,it.P,cm.deltaEITP(...a,...b),cm.deltaEITPChromaOnly(...a,...b),cm.deltaEITP(...a,...c),J('deltaEuv')(...a,...b),J('deltaEuv')(...a,...c)]);
 }
 table('XyzDifferences',rows);
}
{
 const rows=[];
 for(const g of ['bt709','p3dci']){
  S.gamut=g;
  const wp=ctx.meterTargetWhitePoint();
  for(let i=0;i<12;i++){
   const yw1=range(80,300),yw2=range(80,300);
   const a=i===0?[0,0,0]:[range(0,1)*yw1,range(0,1)*yw1,range(0,1)*yw1];
   const b=i===1?[0,0,0]:[range(0,1)*yw2,range(0,1)*yw2,range(0,1)*yw2];
   rows.push([g==='bt709'?0:1,...a,yw1,...b,yw2,J('deltaELuv')(...a,yw1,...b,yw2,wp.X,wp.Y,wp.Z),J('deltaELuvHCFR')(...a,yw1,...b,yw2)]);
  }
 }
 S.gamut='bt709';
 table('Luv',rows);
}
table('Lstar',[-0.5,-0.001,0,0.001,0.008856,0.008857,0.01,0.18,0.5,1,1.5].map(v=>[v,J('ynToLstar')(v),J('cieLstar')(v*100,100),J('lstar')(v*100,100)]));
table('Cct',[[0.3127,0.3290],[0.3457,0.3585],[0.314,0.351],[0.4476,0.4074],[0.2807,0.2884],[0.64,0.33],[0.15,0.06],[0.3,0.1858],[0.3,0],[0.25,0.25],[0.5,0.42],[0.3324,0.3411]].map(r=>[...r,cm.meterCctFromXy(...r)]));
{
 const rows=[];
 const whites=[[0.3127,0.3290],[0.3457,0.3585],[0.314,0.351],[0.2807,0.2884],[0,0.3]];
 for(const f of whites) for(const t of whites){
  const x=[range(0,100),range(0,100),range(0,100)];
  const o=cm.meterBradfordAdaptXyz(...x,{x:f[0],y:f[1]},{x:t[0],y:t[1]});
  rows.push([...x,...f,...t,o.X,o.Y,o.Z]);
 }
 table('Bradford',rows);
}
{
 const rows=[];
 const keys=['bt709','bt2020','p3dci'];
 for(let ti=0;ti<3;ti++) for(let pi=0;pi<3;pi++) for(const [x,y,level] of [[0.64,0.33,1],[0.3,0.6,0.75],[0.15,0.06,0.5],[0.3127,0.329,0.4],[0.45,0.4,1],[0.2,0.5,0],[0.7,0.5,0.5],[0.3,0,0.5]]){
  const r=cm.saturationStimulusForGamuts({chromaticity:[x,y],level,target_xyz_to_rgb:G[keys[ti]].xyzToRgb,transport_xyz_to_rgb:G[keys[pi]].xyzToRgb});
  rows.push([ti,pi,x,y,level,...(r?[...r.rgb,r.target_y]:[NaN,NaN,NaN,NaN])]);
 }
 table('Saturation',rows);
}
// Signal code policies.
{
 const rows=[];
 const modes=['sdr','hdr10','hlg','dv'];
 const strategies=['standard','two_point_ycbcr_headroom','autocal_26_codes','hdr20_codes','dv_series','extended_sdr_codes','legal_sdr_ddc_codes','pq_luminance_percent'];
 const stimuli=[-5,0,0.4,1.4,2,2.7,5,7.5,10,33.3,50,75,99.95,100,104.5,109,120];
 const configs=[];
 for(let m=0;m<4;m++) for(let lim=0;lim<2;lim++) for(let s=0;s<8;s++) for(const bpc of [0,8,10,12]) for(const cf of [0,1]){
  if(s===3){ for(const [ul,fu] of [[0,0],[1,0],[1,1]]) configs.push([m,lim,s,bpc,cf,ul,fu,0,0,0]); }
  else if(s===4){ for(const db of [0,8,10,12]) for(const df of [0,1]) configs.push([m,lim,s,bpc,cf,0,0,db,df,0]); }
  else if(s===7){ for(const pk of [1000,4000]) configs.push([m,lim,s,bpc,cf,0,0,0,0,pk]); }
  else configs.push([m,lim,s,bpc,cf,0,0,0,0,0]);
 }
 for(const c of configs){
  const [m,lim,s,bpc,cf,ul,fu,db,df,pk]=c;
  const input={signal_mode:modes[m],pattern_range:lim?'limited':'full',color_format:cf};
  if(s>0) input[strategies[s]]=true;
  if(bpc) input.max_bpc=bpc;
  if(ul) input.hdr20_use_limited=1;
  if(fu) input.hdr20_full=1;
  if(db) input.dv_series_code_bits=db;
  if(df) input.dv_series_full_range=1;
  if(pk) input.signal_peak_nits=pk;
  const p=cm.signalCodePolicy(input);
  if(!p){ rows.push([...c,0,NaN,NaN,NaN,NaN,NaN,NaN,NaN,NaN,NaN]); continue; }
  // thin the stimulus list for the less interesting combinations
  const list=((cf===1&&s!==2&&s!==1)||bpc===12||m===2||(bpc===0&&s>4)||(bpc===8&&m>1))?[50,100]:stimuli;
  for(const st of list){
   const r=cm.signalPercentToCode(p,st);
   rows.push([...c,1,p.input_bits,p.legal_min,p.nominal_white_code,p.allows_above_nominal_white?1:0,p.maximum_stimulus_percent,st,r.code,cm.codeToSignalFraction(p,r.code),cm.codeToSignalFraction(p,r.code+7.5)]);
  }
 }
 table('SignalCodes',rows);
}
// Target contexts.
{
 const callers=['autocal_1d','autocal_3d','browser_chart'];
 const modes=['sdr','hdr10','hlg','dv'];
 const gammas=['bt1886','2.2','2.4','srgb','st2084','hlg'];
 const srows=[],lin=[],lum=[],rel=[],chart=[];
 for(let c=0;c<3;c++) for(let m=0;m<4;m++) for(let g=0;g<6;g++){
  const k=cm.calibrationTargetContext({caller_policy:callers[c],signal_mode:modes[m],target_gamma:gammas[g]});
  srows.push('  ["'+[callers[c],modes[m],gammas[g],k.transfer_policy,k.normalization_policy,k.dv_tunnel_policy].join('", "')+'"],');
  for(const s of [-0.2,0,0.02,0.04,0.3,0.5,1,1.09]) lin.push([c,m,g,s,cm.targetLinearForContext(k,s)]);
  if(c===0) for(const pk of [100,109]){
   const kk=cm.calibrationTargetContext({caller_policy:callers[c],signal_mode:modes[m],target_gamma:gammas[g],sdr_signal_peak:pk});
   for(const [w,b] of [[100,0],[180,0.08],[650,0]]) for(const st of [-1,0,2,10,50,75,100,105,109,120]) lum.push([m,g,pk,st,w,b,cm.targetLuminanceForContext(kk,st,w,b)]);
  }
  if(c===1) for(const [w,b] of [[100,0],[180,0.08],[100,100]]) for(const s of [-0.1,0,0.1,0.5,0.9,1,1.1]) rel.push([m,g,s,w,b,cm.targetRelativeLuminanceForContext(k,s,w,b)]);
  if(c===2&&m===0&&g<4) for(const [w,b] of [[100,0],[180,0.08],[120,0.5]]) for(const s of [-0.1,0,0.02,0.1,0.5,0.9,1,1.1]) chart.push([m,g,s,w,b,cm.browserTargetLuminanceForContext(k,s,w,b)]);
 }
 out.push(' public static readonly string[][] ContextPolicies =\n [\n'+srows.join('\n')+'\n ];\n');
 // chart-only tunnel policies
 const dv=[];
 for(const map of ['1','2','']){const k=cm.calibrationTargetContext({caller_policy:'browser_chart',signal_mode:'dv',target_gamma:'st2084',dv_map_mode:map});dv.push('  ["'+[map,k.dv_tunnel_policy,k.dv_map_mode,k.dv_interface,String(k.signal_peak_nits),String(k.gamma_exponent)].join('", "')+'"],');}
 out.push(' public static readonly string[][] ChartDvPolicies =\n [\n'+dv.join('\n')+'\n ];\n');
 table('TargetLinear',lin);table('TargetLuminance1D',lum);table('TargetRelative3D',rel);table('ChartSdrTargets',chart);
 const dvr=[];
 for(const pk of [0,100,600,1000,4000]) for(const ire of [-5,0,10,50,58,75,90,100,110]) dvr.push([ire,pk,J('meterDvAbsoluteChartTargetLuminance')(ire,pk,null),J('meterDvRelativeChartTargetLuminance')(ire,pk,null)]);
 table('ChartDvTargets',dvr);
}
// RGB balance.
{
 const rows=[],hc=[],cp=[];
 const gk=['bt709','bt2020','p3dci'];
 for(let gi=0;gi<3;gi++) for(let i=0;i<8;i++){
  S.gamut=gk[gi];
  const wy=range(80,300);
  const white={X:wy*range(0.93,0.97),Y:wy,Z:wy*range(1.0,1.12)};
  const ire=[0,5,10,20,40,60,80,100][i];
  const frac=Math.pow(Math.max(ire,1)/100,2.2);
  const y=i===3&&gi===0?0:wy*frac*range(0.9,1.1);
  const rd={X:y*range(0.9,1.0),Y:y,Z:y*range(0.95,1.15),ire};
  S.peak=range(90,280); S.tgtLum=S.peak*frac;
  for(const mode of ['absolute','eotf']){
   const a=J('rgbBalanceLstar')(rd,white,mode,0,false),p=J('rgbBalanceLstar')(rd,white,mode,0,true),h=J('rgbBalanceHCFR')(rd,white,mode,0);
   rows.push([gi,mode==='eotf'?1:0,rd.X,rd.Y,rd.Z,white.X,white.Y,white.Z,ire,S.tgtLum,S.peak,a.R,a.G,a.B,p.R,p.G,p.B,p.gain==null?NaN:p.gain,a.noChroma?0:1]);
   hc.push([gi,mode==='eotf'?1:0,rd.X,rd.Y,rd.Z,white.X,white.Y,white.Z,S.tgtLum,h.R,h.G,h.B,h.noChroma?0:1]);
  }
  // colour patches
  const black={X:range(0,0.05),Y:range(0,0.05),Z:range(0,0.05)};
  const tgt=i===7?{X:0,Y:0,Z:0}:{X:wy*range(0.05,0.6),Y:wy*range(0.05,0.6),Z:wy*range(0.02,0.6)};
  const meas={X:tgt.X*range(0.9,1.1)+0.01,Y:tgt.Y*range(0.9,1.1)+0.01,Z:tgt.Z*range(0.9,1.1)+0.01};
  S.target=tgt;
  for(const incl of [false,true]) for(const useBlack of [false,true]){
   const r=J('meterColorPatchRgbBalance')(meas,white,useBlack?black:null,incl);
   cp.push([gi,incl?1:0,useBlack?1:0,meas.X,meas.Y,meas.Z,tgt.X,tgt.Y,tgt.Z,white.X,white.Y,white.Z,black.X,black.Y,black.Z,r.R,r.G,r.B,r.noChroma?0:1]);
  }
 }
 // pure primaries, where one or two channels are idle
 S.gamut='bt709';
 for(const t of [[41.24564,21.26729,1.93339],[35.75761,71.51522,11.91920],[18.04375,7.21750,95.03041]]){
  const white={X:95.047,Y:100,Z:108.883};
  const tgt={X:t[0],Y:t[1],Z:t[2]},meas={X:t[0]*1.03+0.2,Y:t[1]*0.98+0.1,Z:t[2]*1.01+0.3};
  S.target=tgt;
  for(const incl of [false,true]){
   const r=J('meterColorPatchRgbBalance')(meas,white,null,incl);
   cp.push([0,incl?1:0,0,meas.X,meas.Y,meas.Z,tgt.X,tgt.Y,tgt.Z,white.X,white.Y,white.Z,0,0,0,r.R,r.G,r.B,r.noChroma?0:1]);
  }
 }
 table('BalanceLstar',rows);table('BalanceUnit',hc);table('BalanceColorPatch',cp);
 table('ShadowGain',[-10,0,5,30,50,100,150].map(i=>[i,J('meterPerceptualRgbBalanceGain')({ire:i})]));
}
process.stdout.write('// Generated by running the specification JavaScript; do not edit by hand.\nnamespace Tpgc.Tests.Color;\n\ninternal static class JsVectors\n{\n'+out.join('\n')+'}\n');

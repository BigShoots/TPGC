use strict;
use warnings;
use PGMath qw(pq_encode_normalized pq_decode_normalized pq_decode_nits xyz_to_ictcp delta_e_itp_xyz
 bt1886_luminance_1d_ab bt1886_relative_luminance_3d_root_blend xyz_to_lab delta_e_2000_lab delta_e_2000_xyz
 bradford_adapt_xyz matrix3_inverse);
use PGCalibrationMath qw(calibration_target_context target_linear_for_context target_luminance_for_context
 target_relative_luminance_for_context hlg_system_gamma hlg_oetf hlg_inverse_oetf hlg_display_rgb_relative
 gamut_xy_definition calibration_rgb_to_xyz_matrix named_gamut_matrix saturation_stimulus_for_gamuts);

my @out;
sub num {
 my ($v)=@_;
 return "double.NaN" if(!defined($v) || $v != $v);
 my $s=sprintf("%.17g",$v);
 $s.=".0" if($s !~ /[.eE]/ && $s !~ /inf|nan/i);
 return $s;
}
sub table {
 my ($name,$rows)=@_;
 push @out," public static readonly double[][] $name =\n [\n".join("\n",map { "  [".join(", ",map { num($_) } @{$_})."]," } @{$rows})."\n ];\n";
}
my $seed=4242;
sub rnd { $seed=($seed*1103515245+12345)%2147483648; return $seed/2147483648; }
sub range { return $_[0]+($_[1]-$_[0])*rnd(); }

table("PqEncode",[map { [$_,pq_encode_normalized($_)] } (-1,0,1e-4,0.005,0.1,1,10,100,203,1000,4000,10000,20000)]);
table("PqDecode",[map { [$_,pq_decode_normalized($_),pq_decode_nits($_)] } (-0.1,0,0.001,0.01,0.1,0.25,0.5,0.5081,0.75,0.9,1,1.2)]);
{
 my @rows;
 for my $p ([100,0],[100,0.05],[120,0.3],[250,1],[100,150],[80,-1]) {
  for my $v (0,0.02,0.1,0.25,0.5,0.75,1,1.09) {
   push @rows,[$v,@{$p},bt1886_luminance_1d_ab($v,@{$p}),bt1886_relative_luminance_3d_root_blend($v,@{$p})];
  }
 }
 table("Bt1886",\@rows);
}
table("HlgGamma",[map { [$_,hlg_system_gamma($_)] } (100,300,400,600,1000,1500,2000,2500,4000)]);
table("HlgOetf",[map { [$_,hlg_oetf($_),hlg_inverse_oetf($_)] } (0,0.001,1/12,0.084,0.2,0.5,1)]);
{
 my @rows;
 for my $p ([1000,0],[1000,0.005],[600,0.1],[4000,0]) {
  for my $i (0..5) {
   my @rgb=$i==0 ? (0,0,0) : $i==1 ? (1,0,0) : $i==2 ? (0.5,0.5,0.5) : (rnd(),rnd(),rnd());
   push @rows,[@rgb,@{$p},@{hlg_display_rgb_relative(\@rgb,@{$p})}];
  }
 }
 table("HlgDisplayRgbRelative",\@rows);
}
{
 my @rows;
 my @white=(0.95047,1,1.08883);
 my @xyz=([0.2,0.3,0.4],[0.001,0.002,0.001],[0,0,0],[-0.01,0.005,-0.02],[0.5,0.2,0.05]);
 push @xyz,[range(0,0.95),range(0,1),range(0,1.08)] for(1..8);
 for my $i (0..$#xyz) {
  my $a=$xyz[$i]; my $b=$xyz[($i*5+2)%@xyz];
  my $lab=xyz_to_lab($a,\@white);
  my $labf=xyz_to_lab($a,\@white,"ratio_floor_1e_minus_9");
  push @rows,[@{$a},@{$b},@{$lab},@{$labf},delta_e_2000_xyz($a,$b,\@white),delta_e_2000_xyz($a,$b,\@white,"ratio_floor_1e_minus_9")];
 }
 table("LabAndDe2000",\@rows);
}
{
 my @rows;
 for my $i (1..40) {
  my @a=(range(0,100),range(-100,100),range(-100,100));
  my @b=$i%2 ? (range(0,100),range(-100,100),range(-100,100)) : ($a[0]+range(-3,3),$a[1]+range(-3,3),$a[2]+range(-3,3));
  push @rows,[@a,@b,delta_e_2000_lab(\@a,\@b)];
 }
 table("De2000",\@rows);
}
{
 my @rows;
 my @xyz=([0,0,0],[95.047,100,108.883],[0.01,0.01,0.01],[41.24,21.26,1.93],[950,1000,1089],[20000,20000,20000],[-1,2,3]);
 push @xyz,[range(0,1200),range(0,1200),range(0,1200)] for(1..15);
 for my $i (0..$#xyz) {
  my $a=$xyz[$i]; my $b=$xyz[($i*7+3)%@xyz];
  my $it=xyz_to_ictcp(@{$a});
  push @rows,[@{$a},@{$b},$it->{I},$it->{T},$it->{P},delta_e_itp_xyz(@{$a},@{$b})];
 }
 table("Itp",\@rows);
}
{
 my @rows;
 my @whites=([0.3127,0.3290],[0.3457,0.3585],[0.314,0.351],[0.2807,0.2884],[0,0.3]);
 for my $f (@whites) { for my $t (@whites) {
  my @x=(range(0,100),range(0,100),range(0,100));
  push @rows,[@x,@{$f},@{$t},bradford_adapt_xyz(@x,@{$f},@{$t})];
 } }
 table("Bradford",\@rows);
}
{
 my @rows;
 my @names=qw(bt709 bt2020 p3d65 p3dci);
 for my $i (0..3) {
  my $def=gamut_xy_definition($names[$i]);
  my $m=calibration_rgb_to_xyz_matrix($def,caller_contract=>"autocal3d");
  my $d=calibration_rgb_to_xyz_matrix($def,caller_contract=>"dolby_vision_profile");
  my $p=named_gamut_matrix($names[$i]);
  my $inv=matrix3_inverse($m);
  push @rows,[$i,(map { @{$_} } @{$m}),(map { @{$_} } @{$d}),(map { @{$_} } @{$p}),(map { @{$_} } @{$inv})];
 }
 table("GamutMatrices",\@rows);
 my @sat;
 for my $ti (0..3) { for my $pi (0..3) {
  for my $c ([0.64,0.33,1],[0.3,0.6,0.75],[0.15,0.06,0.5],[0.3127,0.329,0.4],[0.45,0.4,1],[0.7,0.5,0.5]) {
   my $t=matrix3_inverse(named_gamut_matrix($names[$ti],matrix_source=>"derived"));
   my $p=matrix3_inverse(named_gamut_matrix($names[$pi],matrix_source=>"derived"));
   my $r=saturation_stimulus_for_gamuts({chromaticity=>[$c->[0],$c->[1]],level=>$c->[2],target_xyz_to_rgb=>$t,transport_xyz_to_rgb=>$p});
   push @sat,[$ti,$pi,@{$c},($r ? (@{$r->{rgb}},$r->{target_y}) : (undef,undef,undef,undef))];
  }
 } }
 table("Saturation",\@sat);
}
{
 my @callers=qw(autocal_1d autocal_3d browser_chart);
 my @modes=qw(sdr hdr10 hlg dv);
 my @gammas=qw(bt1886 2.2 2.4 srgb st2084 hlg);
 my (@s,@lin,@lum,@rel);
 for my $c (0..2) { for my $m (0..3) { for my $g (0..5) {
  my $k=calibration_target_context({caller_policy=>$callers[$c],signal_mode=>$modes[$m],target_gamma=>$gammas[$g]});
  push @s,'  ["'.join('", "',$callers[$c],$modes[$m],$gammas[$g],$k->{transfer_policy},$k->{normalization_policy},$k->{dv_tunnel_policy}).'"],';
  push @lin,[$c,$m,$g,$_,target_linear_for_context($k,$_)] for(-0.2,0,0.02,0.04,0.3,0.5,1,1.09);
  if($c==0) { for my $pk (100,109) {
   my $kk=calibration_target_context({caller_policy=>$callers[$c],signal_mode=>$modes[$m],target_gamma=>$gammas[$g],sdr_signal_peak=>$pk});
   for my $wb ([100,0],[180,0.08],[650,0]) { for my $st (-1,0,2,10,50,75,100,105,109,120) {
    push @lum,[$m,$g,$pk,$st,@{$wb},target_luminance_for_context($kk,$st,@{$wb})];
   } }
  } }
  if($c==1) { for my $wb ([100,0],[180,0.08],[100,100]) { for my $sg (-0.1,0,0.1,0.5,0.9,1,1.1) {
   push @rel,[$m,$g,$sg,@{$wb},target_relative_luminance_for_context($k,$sg,@{$wb})];
  } } }
 } } }
 push @out," public static readonly string[][] ContextPolicies =\n [\n".join("\n",@s)."\n ];\n";
 table("TargetLinear",\@lin); table("TargetLuminance1D",\@lum); table("TargetRelative3D",\@rel);
}
binmode(STDOUT);
print "// Generated by running the specification Perl modules; do not edit by hand.\nnamespace Tpgc.Tests.Color;\n\ninternal static class PerlVectors\n{\n".join("\n",@out)."}\n";

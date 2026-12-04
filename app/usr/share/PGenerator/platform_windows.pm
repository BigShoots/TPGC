# TPGC: Windows platform layer.
#
# Loaded by PGeneratord.pl after every shared module when the daemon runs on
# the Windows runtime (MSYS2/Cygwin Perl). The shared modules are written for
# the Raspberry Pi; the subs defined here replace the ones that touch Pi
# hardware (DRM/KMS, the root helper, boot settings) with Windows versions.
# Keeping the replacements in this one file leaves the shared modules
# identical to PGenerator+, so the two products stay in step.
use strict;
use warnings;
no warnings 'redefine';
our ($device_model,$is_kms,$is_rpi_kms_model,$is_rpi_4,%pgenerator_conf);

$main::pg_platform="windows";

sub pg_platform_is_windows (@) { return 1; }

###############################################
#           Get Conf Function                 #
###############################################
# No distro or board check: any Windows PC is a valid host.
sub get_conf (@) {
 $device_model="Windows PC";
 $is_kms=0;
 $is_rpi_kms_model=0;
 $is_rpi_4=0;
 &get_pgenerator_conf();
 &sync_pattern_bits_default();
}

return 1;

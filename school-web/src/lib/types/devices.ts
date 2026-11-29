// ---- Class devices and nursery sign-in (ClassDeviceService) ----

export interface ClassDevicePupilDto {
  studentId: string;
  firstName: string;
  lastName: string;
  hasCode: boolean;
  /** Set while the pupil is locked out after too many wrong codes. */
  lockedUntil: string | null;
  /** Locked out twice: the pupil can't sign in until the teacher sets a new code. */
  needsNewCode: boolean;
}
export interface ClassDeviceDto {
  id: string;
  label: string | null;
  registeredAt: string;
  expiresAt: string;
  lastSeenAt: string | null;
}
/** GET/PUT /api/school/classes/{id}/device-sign-in. `allowed` is false for a level with student logins. */
export interface ClassDeviceSettingsDto {
  classId: string;
  className: string;
  enabled: boolean;
  allowed: boolean;
  pupils: ClassDevicePupilDto[];
  devices: ClassDeviceDto[];
}
/** POST /api/school/classes/{id}/device-link: single use, 10 minutes. */
export interface ClassDeviceLinkDto {
  code: string;
  expiresAt: string;
}
export interface PupilCodeDto {
  studentId: string;
  hasCode: boolean;
}

/** POST /api/class-device/register */
export interface ClassDeviceRegisteredDto {
  deviceToken: string;
  className: string;
  schoolName: string;
  expiresAt: string;
}
export interface DevicePupilDto {
  studentId: string;
  firstName: string;
  photoUrl: string | null;
}
/** GET /api/class-device */
export interface ClassDeviceViewDto {
  className: string;
  schoolName: string;
  expiresAt: string;
  pupils: DevicePupilDto[];
}
/** POST /api/class-device/sign-in */
export interface PupilSignedInDto {
  pupilToken: string;
  firstName: string;
  expiresAt: string;
}
/** GET /api/class-device/me */
export interface PupilMeDto {
  firstName: string;
  className: string;
  schoolName: string;
  expiresAt: string;
  playEnabled: boolean;
}
